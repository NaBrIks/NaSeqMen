// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.IO;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Nodes.Codex;
using NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Nodes.Antigravity;

internal sealed class AntigravityChatsNode : NodeBase
{
    private readonly Func<DesktopAppPresence> _probe;
    private readonly Func<string, CancellationToken, AntigravityConversation[]> _reader;
    private readonly AntigravityReceipts _receipts;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _openedFromGraph = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _serial = new(1);
    private CancellationTokenSource? _lifetime;
    private Task? _poll;
    private ChatRow[]? _last;
    private string? _status;
    private string? _cachedDataDir;
    private string? _lastDataDir;
    private bool? _lastOnline;
    private int _lastPid;
    private nint _lastHwnd;

    public AntigravityChatsNode()
        : this(AntigravityWindow.ProbePresence, AntigravityDesktopSource.Read, null)
    {
    }

    internal AntigravityChatsNode(
        Func<DesktopAppPresence> probe,
        Func<string, CancellationToken, AntigravityConversation[]>? reader = null,
        string? receiptsPath = null)
    {
        _probe = probe;
        _reader = reader ?? AntigravityDesktopSource.Read;
        _receipts = string.IsNullOrWhiteSpace(receiptsPath)
            ? AntigravityReceipts.ForWorkspace()
            : new AntigravityReceipts(receiptsPath);
    }

    public override NodeTypeDescriptor Descriptor { get; } = new()
    {
        TypeId = "antigravity.chats",
        DisplayName = "Antigravity Chats",
        Category = "Notifications",
        Description = "Reads the status of recent Google Antigravity conversations.",
        Color = "#4c5e83",
        Inputs =
        [
            new() { Id = "read", Label = "Read", Direction = PortDirection.Input, DataType = PortDataType.Event },
            new() { Id = "open", Label = "Open", Direction = PortDirection.Input, DataType = PortDataType.String },
        ],
        Outputs =
        [
            new() { Id = "notifications", Label = "Notifications", Direction = PortDirection.Output, DataType = PortDataType.Object },
        ],
        Parameters =
        [
            new()
            {
                Key = "dataDirectory",
                Label = "Data Directory",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = "Auto (process / user profile)",
                Inline = false,
                Description = "Optional override for the Antigravity data folder. Leave empty for automatic process-based detection.",
            },
            new()
            {
                Key = "hideWhenOffline",
                Label = "Hide chats when app is closed",
                Kind = ParameterKind.Boolean,
                DefaultValue = true,
                Inline = true,
                Description = "Clear emitted chats while Google Antigravity has no live window, and reload automatically when it starts or updates.",
            },
        ],
    };

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _last = null;
        _status = null;
        _lastOnline = null;
        _lastPid = 0;
        _lastHwnd = 0;
        _lastDataDir = null;
        _openedFromGraph.Clear();
        try
        {
            foreach (var (id, ts) in _receipts.LoadAll())
                _openedFromGraph[id] = ts;
        }
        catch (IOException)
        {
            // Keep node running even if an external receipt lock fails transiently.
        }
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _lifetime.Token;
        _poll = Task.Run(() => PollAsync(token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_lifetime is null) return;
        try
        {
            await _lifetime.CancelAsync().ConfigureAwait(false);
            if (_poll is not null)
                await _poll.ConfigureAwait(false);
        }
        finally
        {
            _lifetime.Dispose();
            _lifetime = null;
            _poll = null;
        }
    }

    public override async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    public override async Task OnInputAsync(string port, FlowMessage message, CancellationToken cancellationToken)
    {
        if (port == "read")
        {
            await RefreshAsync(message, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (port != "open" ||
            (message.Properties.TryGetValue("chatSource", out var source) && source is not "antigravity"))
            return;

        var id = message.PayloadAsString();
        var presence = _probe();
        var dataDir = ResolveDataDir(presence);
        var target = await Task.Run(
            () => _reader(dataDir, cancellationToken).FirstOrDefault(row => row.Id == id), cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidOperationException("antigravity.notification_unavailable");
        await Task.Run(() => AntigravityWindow.Open(target.ConversationId, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

        DateTimeOffset? recordedAt = null;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var viewed = AntigravityDesktopSource.ReadViewed(dataDir, target.ConversationId);
            if (viewed.HasValue && viewed != target.Viewed)
            {
                recordedAt = viewed.Value;
                break;
            }
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
        var openTime = recordedAt ?? DateTimeOffset.UtcNow;
        _openedFromGraph[target.Id] = openTime;
        try
        {
            _receipts.RecordOpen(target.Id, openTime);
        }
        catch (IOException)
        {
            // Do not fail chat activation if disk persistence is transiently locked.
        }
        await RefreshAsync(message, cancellationToken).ConfigureAwait(false);
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            do
            {
                try
                {
                    await RefreshAsync(null, cancellationToken).ConfigureAwait(false);
                }
                catch (SqliteSchemaException)
                {
                    ReportStatus("antigravity.schema_unsupported");
                }
                catch (Exception exception) when (IsSourceError(exception))
                {
                    ReportStatus("antigravity.source_unavailable");
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task RefreshAsync(FlowMessage? request, CancellationToken cancellationToken)
    {
        Task delivery = Task.CompletedTask;
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var presence = _probe();
            var dataDir = ResolveDataDir(presence);
            var hideWhenOffline = GetBool("hideWhenOffline", true);

            if (!presence.IsOnline && hideWhenOffline)
            {
                ReportStatus("antigravity.app_offline");
                PublishWidgetState(new { online = false, dataDirectory = dataDir });

                var shouldEmitOffline = request is not null || _lastOnline != false || (_last is { Length: > 0 });
                _last = [];
                _lastOnline = false;
                _lastPid = 0;
                _lastHwnd = 0;
                _lastDataDir = dataDir;

                if (shouldEmitOffline)
                {
                    var outgoing = (request ?? new FlowMessage()).WithPayload(ChatRow.Serialize([]));
                    outgoing.Properties["chatSource"] = "antigravity";
                    outgoing.Properties["sourceOnline"] = false;
                    delivery = EmitAsync("notifications", outgoing, cancellationToken);
                }
            }
            else
            {
                var restarted = presence.IsOnline &&
                                (_lastOnline != true ||
                                 presence.ProcessId != _lastPid ||
                                 presence.WindowHandle != _lastHwnd ||
                                 !string.Equals(_lastDataDir, dataDir, StringComparison.OrdinalIgnoreCase));

                ChatRow[] rows;
                try
                {
                    rows = await Task.Run(
                        () => Project(_reader(dataDir, cancellationToken), _openedFromGraph),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (SqliteSchemaException)
                {
                    ReportStatus("antigravity.schema_unsupported");
                    PublishWidgetState(new { online = presence.IsOnline, schemaUnsupported = true, dataDirectory = dataDir });
                    if (request is not null || _last is { Length: > 0 })
                    {
                        var empty = (request ?? new FlowMessage()).WithPayload(ChatRow.Serialize([]));
                        empty.Properties["chatSource"] = "antigravity";
                        empty.Properties["sourceOnline"] = false;
                        _last = [];
                        _lastOnline = false;
                        delivery = EmitAsync("notifications", empty, cancellationToken);
                    }
                    else
                    {
                        _last = [];
                    }
                    goto Deliver;
                }

                ReportStatus(presence.IsOnline ? "antigravity.source_connected" : "antigravity.app_offline");
                PublishWidgetState(new { online = presence.IsOnline, processId = presence.ProcessId, dataDirectory = dataDir });

                var shouldEmit = request is not null ||
                                 restarted ||
                                 _last is null ||
                                 !_last.SequenceEqual(rows) ||
                                 _lastOnline != presence.IsOnline;

                _last = rows;
                _lastOnline = presence.IsOnline;
                _lastPid = presence.ProcessId;
                _lastHwnd = presence.WindowHandle;
                _lastDataDir = dataDir;

                if (shouldEmit)
                {
                    var outgoing = (request ?? new FlowMessage()).WithPayload(ChatRow.Serialize(rows));
                    outgoing.Properties["chatSource"] = "antigravity";
                    outgoing.Properties["sourceOnline"] = presence.IsOnline;
                    delivery = EmitAsync("notifications", outgoing, cancellationToken);
                }
            }
        }
        catch (Exception exception) when (IsSourceError(exception))
        {
            ReportStatus("antigravity.source_unavailable");
            throw;
        }
        finally
        {
            _serial.Release();
        }

    Deliver:
        await delivery.ConfigureAwait(false);
    }

    private string ResolveDataDir(DesktopAppPresence presence)
        => DesktopProcessProbe.ResolveDataDirectory(
            GetString("dataDirectory"),
            presence.DiscoveredDataDir,
            ref _cachedDataDir,
            "ANTIGRAVITY_APP_DATA_DIR",
            ".gemini",
            "antigravity");

    internal static ChatRow[] Project(IEnumerable<AntigravityConversation> rows,
        IReadOnlyDictionary<string, DateTimeOffset>? openedFromGraph = null) =>
        ChatDisplayOrder.Sort(rows.Select(row =>
            {
                DateTimeOffset? effectiveTime = null;
                if (row.State == "read")
                {
                    var nativeTime = row.Viewed ?? row.Updated;
                    effectiveTime = openedFromGraph is not null && openedFromGraph.TryGetValue(row.Id, out var opened) && opened > nativeTime
                        ? opened
                        : nativeTime;
                }
                return new ChatRow(row.Id, AntigravityDesktopSource.DisplayTitle(row.Title), row.State, "antigravity", effectiveTime);
            }),
            row => row.State, row => row.OpenedAt);

    internal static bool IsSourceError(Exception error) =>
        error is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException;

    private void ReportStatus(string status)
    {
        if (Interlocked.Exchange(ref _status, status) != status)
            Context.ReportStatus(status);
    }
}
