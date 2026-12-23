using System.Net.WebSockets;
using System.Threading.Channels;

namespace NaSeqMen.Nodes.NaFlexDeck;

internal sealed class PanelConnection : IDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly Channel<object> _events = Channel.CreateBounded<object>(32);
    private readonly object _gate = new();
    private readonly string _expectedDevice;
    private TaskCompletionSource<PanelState>? _pending;
    private int _request;
    private int _pendingOp;
    private int _closing;
    private int _closeAttempted;
    private (string Profile, int Generation, Notification[] Rows)? _lastNotifications;
    private (string Profile, int Generation, string[] Sources)? _lastSources;
    public PanelState? State { get; private set; }
    public Guid Session { get; } = Guid.NewGuid();

    public PanelConnection(string token, string expectedDevice)
    {
        _expectedDevice = expectedDevice;
        _socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        _socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
    }

    public async Task RunAsync(Uri endpoint, Func<PanelConnection, object, CancellationToken, Task> publish,
        CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using (var opening = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            opening.CancelAfter(TimeSpan.FromSeconds(8));
            await _socket.ConnectAsync(endpoint, opening.Token);
            if (await ReceiveAsync(opening.Token) is not "hello") throw new InvalidDataException("naflexdeck.noHello");
        }

        var receiver = ReceiveLoopAsync(lifetime.Token);
        Task dispatcher = Task.CompletedTask;
        try
        {
            await RequestAsync(PanelProtocol.Read, null, null, lifetime.Token);
            dispatcher = DispatchAsync(publish, lifetime.Token);
            await await Task.WhenAny(receiver, dispatcher);
        }
        finally
        {
            await CloseGracefullyAsync().ConfigureAwait(false);
            lifetime.Cancel();
            _socket.Abort();
            _events.Writer.TryComplete();
            await Task.WhenAll(receiver, dispatcher).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            ClearPending();
        }
    }

    public async Task CloseGracefullyAsync()
    {
        Volatile.Write(ref _closing, 1);
        if (Interlocked.Exchange(ref _closeAttempted, 1) != 0)
            return;

        if (_socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            return;

        var acquired = false;
        try
        {
            acquired = await _writer.WaitAsync(400).ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        if (!acquired)
            return;

        try
        {
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", closeCts.Token)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            // Ignore shutdown send errors; caller falls back to Abort().
        }
        finally
        {
            _writer.Release();
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        Exception? failure = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var next = await ReceiveAsync(ct);
                if (next is PanelState state)
                {
                    PanelStateUpdate? update = null;
                    lock (_gate)
                    {
                        if ((_expectedDevice.Length > 0 && state.Device != _expectedDevice) ||
                            (State is {} prior && state.Device != prior.Device))
                            throw new InvalidDataException("naflexdeck.deviceMismatch");
                        if (state.Request != 0 && (state.Request != _request || _pending == null))
                            throw new InvalidDataException("naflexdeck.unexpectedResponse");
                        if (State is {} old && (state.Generation < old.Generation ||
                            (state.Generation == old.Generation && state.Profile != old.Profile)))
                            throw new InvalidDataException("naflexdeck.invalidGeneration");
                        if (State is null && state.Request == 0)
                            throw new InvalidDataException("naflexdeck.unexpectedResponse");
                        if (state.Ok || State != null)
                        {
                            var profileChanged = State?.Generation != state.Generation || State?.Profile != state.Profile;
                            var reportTheme = State?.Theme != state.Theme ||
                                (state.Ok && state.Request != 0 && _pendingOp is (PanelProtocol.Read or PanelProtocol.SetTheme));
                            if (profileChanged || reportTheme || (state.Request == 0 && !state.Ok))
                                update = new PanelStateUpdate(state, profileChanged, reportTheme);
                            State = state;
                        }
                        if (state.Request > 0)
                        {
                            _pending!.TrySetResult(state);
                            _pending = null;
                        }
                    }
                    if (update != null && !_events.Writer.TryWrite(update)) throw new InvalidDataException("naflexdeck.overflow");
                }
                else if (next is PanelEvent ev)
                {
                    if (IsCurrent(ev.Profile, ev.Generation) && !_events.Writer.TryWrite(ev))
                        throw new InvalidDataException("naflexdeck.overflow");
                }
                else throw new InvalidDataException("naflexdeck.invalidWire");
            }
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally { ClearPending(failure); }
    }

    private void ClearPending(Exception? error = null)
    {
        lock (_gate)
        {
            State = null;
            _pending?.TrySetException(error ?? new IOException("naflexdeck.disconnected"));
            _pending = null;
        }
    }

    public bool IsCurrent(string profile, int generation)
    {
        lock (_gate) return State is {} state && state.Profile == profile && state.Generation == generation;
    }

    public PanelState? Snapshot()
    {
        lock (_gate) return State;
    }

    private async Task DispatchAsync(Func<PanelConnection, object, CancellationToken, Task> publish, CancellationToken ct)
    {
        await foreach (var item in _events.Reader.ReadAllAsync(ct))
        {
            if (item is PanelEvent ev && !IsCurrent(ev.Profile, ev.Generation)) continue;
            await publish(this, item, ct);
        }
    }

    public async Task<PanelState> RequestAsync(int op, PanelState? observed, string? target, CancellationToken ct)
    {
        await _writer.WaitAsync(ct);
        try { return await ExchangeAsync(op, observed, target, null, ct); }
        finally { _writer.Release(); }
    }

    public async Task WriteNotificationsAsync(PanelState observed, IReadOnlyList<Notification> rows, CancellationToken ct)
    {
        // Keep each snapshot contiguous, even when multiple providers publish at once.
        await _writer.WaitAsync(ct);
        try
        {
            if (Volatile.Read(ref _closing) != 0)
                return;

            if (_lastNotifications is { } last &&
                last.Profile == observed.Profile &&
                last.Generation == observed.Generation &&
                NotificationsEqual(last.Rows, rows))
                return;

            _lastNotifications = null;
            int offset = 0;
            do
            {
                if (Volatile.Read(ref _closing) != 0)
                    return;

                var chunk = new NotificationChunk(rows, offset);
                await ExchangeAsync(PanelProtocol.Write, observed, null, chunk, ct);
                offset += chunk.Count;
            }
            while (offset < rows.Count);

            var snapshot = new Notification[rows.Count];
            for (int i = 0; i < rows.Count; i++)
                snapshot[i] = rows[i];
            _lastNotifications = (observed.Profile, observed.Generation, snapshot);
        }
        finally { _writer.Release(); }
    }

    public async Task WriteSourcesAsync(PanelState observed, IReadOnlyList<string> sources, CancellationToken ct)
    {
        if (!observed.Channels.Contains("sources"))
            return;

        await _writer.WaitAsync(ct);
        try
        {
            if (Volatile.Read(ref _closing) != 0)
                return;

            if (_lastSources is { } last &&
                last.Profile == observed.Profile &&
                last.Generation == observed.Generation &&
                last.Sources.AsSpan().SequenceEqual(sources as string[] ?? [.. sources]))
                return;

            _lastSources = null;
            await ExchangeSourcesAsync(observed, sources, ct);
            _lastSources = (observed.Profile, observed.Generation, sources as string[] ?? [.. sources]);
        }
        finally
        {
            _writer.Release();
        }
    }

    private static bool NotificationsEqual(Notification[] left, IReadOnlyList<Notification> right)
    {
        if (left.Length != right.Count)
            return false;

        for (int i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i])
                return false;
        }

        return true;
    }

    private async Task ExchangeSourcesAsync(PanelState observed, IReadOnlyList<string> sources, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var pending = new TaskCompletionSource<PanelState>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id;
        lock (_gate)
        {
            if (_socket.State != WebSocketState.Open) throw new IOException("naflexdeck.disconnected");
            if (State?.Generation != observed.Generation || State.Profile != observed.Profile)
                throw new InvalidOperationException("naflexdeck.staleProfile");
            id = _request == int.MaxValue ? 1 : _request + 1;
            _request = id;
            _pendingOp = PanelProtocol.Write;
            _pending = pending;
        }

        try
        {
            var bytes = PanelProtocol.WriteSourcesCommand(id, observed, sources);
            await _socket.SendAsync(bytes, WebSocketMessageType.Binary, true, deadline.Token);
            var result = await pending.Task.WaitAsync(deadline.Token);
            if (!result.Ok) throw new InvalidOperationException(result.Error);
        }
        catch (OperationCanceledException)
        {
            _socket.Abort();
            throw;
        }
        finally
        {
            lock (_gate) if (ReferenceEquals(_pending, pending)) _pending = null;
        }
    }

    private async Task<PanelState> ExchangeAsync(int op, PanelState? observed, string? target,
        NotificationChunk? chunk, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var pending = new TaskCompletionSource<PanelState>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id;
        lock (_gate)
        {
            if (_socket.State != WebSocketState.Open) throw new IOException("naflexdeck.disconnected");
            // Recheck every chunk so a partial snapshot cannot cross a profile activation.
            if (op is (PanelProtocol.Select or PanelProtocol.Write) &&
                (observed is null || State?.Generation != observed.Generation || State.Profile != observed.Profile))
                throw new InvalidOperationException("naflexdeck.staleProfile");
            id = _request == int.MaxValue ? 1 : _request + 1;
            _request = id;
            _pendingOp = op;
            _pending = pending;
        }

        try
        {
            var bytes = PanelProtocol.Command(op, id, observed, target, chunk);
            await _socket.SendAsync(bytes, WebSocketMessageType.Binary, true, deadline.Token);
            var result = await pending.Task.WaitAsync(deadline.Token);
            if (!result.Ok) throw new InvalidOperationException(result.Error);
            if (op == PanelProtocol.SetTheme && result.Theme != target)
                throw new InvalidDataException("naflexdeck.themeMismatch");
            return result;
        }
        catch (OperationCanceledException)
        {
            // Once sent the remote command may have succeeded. Reconnect and read instead of replay.
            _socket.Abort();
            throw;
        }
        finally
        {
            lock (_gate) if (ReferenceEquals(_pending, pending)) _pending = null;
        }
    }

    private async Task<object> ReceiveAsync(CancellationToken ct)
    {
        byte[] bytes = new byte[8192];
        int offset = 0;
        for (;;)
        {
            var frame = await _socket.ReceiveAsync(bytes.AsMemory(offset), ct);
            if (frame.MessageType != WebSocketMessageType.Binary) throw new IOException("naflexdeck.disconnected");
            offset += frame.Count;
            if (frame.EndOfMessage) return PanelProtocol.Decode(bytes.AsMemory(0, offset));
            if (offset == bytes.Length) throw new InvalidDataException("naflexdeck.overflow");
        }
    }

    public void Dispose() => _socket.Dispose();
}
