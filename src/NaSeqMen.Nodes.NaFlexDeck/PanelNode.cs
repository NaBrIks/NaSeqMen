using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Core.Telemetry;

namespace NaSeqMen.Nodes.NaFlexDeck;

public sealed class PanelPlugin : INodePlugin
{
    public string PluginId => "naseqmen.naflexdeck";
    public string DisplayName => "NaFlexDeck";
    public IEnumerable<Func<INode>> GetNodeFactories() => [() => new PanelNode()];
}

public sealed class PanelNode : NodeBase
{
    private static PortDefinition Port(string id, string label, PortDirection direction, PortDataType type) =>
        new() { Id = id, Label = label, Direction = direction, DataType = type };

    public override NodeTypeDescriptor Descriptor { get; } = new()
    {
        TypeId = "naflexdeck.panel", DisplayName = "NaFlexDeck panel", Category = "NaFlexDeck",
        Description = "Connects the graph to a panel's controls, notifications, profiles and color schemes.",
        Inputs =
        [
            Port("notifications", "Notifications", PortDirection.Input, PortDataType.Object),
            Port("sources", "Online sources", PortDirection.Input, PortDataType.Object),
            Port("select", "Select profile", PortDirection.Input, PortDataType.String),
            Port("read", "Read profile and color scheme", PortDirection.Input, PortDataType.Event),
            Port("setTheme", "Set color scheme", PortDirection.Input, PortDataType.String)
        ],
        Outputs =
        [
            Port("open", "Open item", PortDirection.Output, PortDataType.String),
            Port("trigger", "Action", PortDirection.Output, PortDataType.String),
            Port("snapshot", "Request notifications", PortDirection.Output, PortDataType.Event),
            Port("profile", "Confirmed profile", PortDirection.Output, PortDataType.String),
            Port("theme", "Confirmed color scheme", PortDirection.Output, PortDataType.String),
            Port("error", "Error", PortDirection.Output, PortDataType.String)
        ],
        Parameters =
        [
            new() { Key = "endpoint", Label = "Panel WebSocket URL", Placeholder = "ws://192.0.2.20:8765/ws" },
            new() { Key = "tokenEnv", Label = "Token environment variable", DefaultValue = "NAFLEXDECK_TOKEN" },
            new() { Key = "deviceId", Label = "Expected device ID" },
            new() { Key = "profiles", Label = "Application profiles", Placeholder = "studio,desk" },
            new()
            {
                Key = "maxNotifications",
                Label = "Max notifications",
                Kind = ParameterKind.Number,
                DefaultValue = 80,
                Description = "Maximum number of sorted chats sent to the panel per update (10..500)."
            }
        ]
    };

    private CancellationTokenSource? _lifetime;
    private Task? _loop;
    private volatile PanelConnection? _connection;
    private string _deviceId = "";
    private HashSet<string> _profiles = [];
    private int _maxNotifications = 80;
    private long _notificationsVersion;
    private long _sourcesVersion;
    private readonly SemaphoreSlim _notificationsGate = new(1, 1);
    private readonly SemaphoreSlim _sourcesGate = new(1, 1);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(GetString("endpoint"), UriKind.Absolute, out var url) ||
            url.Scheme is not ("ws" or "wss") || url.UserInfo.Length > 0 || url.Fragment.Length > 0)
        {
            Context.ReportStatus("naflexdeck.invalidEndpoint");
            return Task.CompletedTask;
        }
        var tokenName = GetString("tokenEnv", "NAFLEXDECK_TOKEN").Trim();
        var token = tokenName.Length == 0 ? null : Environment.GetEnvironmentVariable(tokenName);
        if (string.IsNullOrWhiteSpace(token))
        {
            Context.ReportStatus("naflexdeck.tokenRequired");
            return Task.CompletedTask;
        }
        _deviceId = GetString("deviceId").Trim();
        _profiles = GetString("profiles").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        _maxNotifications = Math.Clamp((int)Math.Round(GetNumber("maxNotifications", 80)), 10, 500);
        _lifetime = new CancellationTokenSource();
        _loop = RunAsync(url, token, _lifetime.Token);
        return Task.CompletedTask;
    }

    private async Task RunAsync(Uri url, string token, CancellationToken ct)
    {
        int delay = 500;
        while (!ct.IsCancellationRequested)
        {
            using var connection = new PanelConnection(token, _deviceId);
            _connection = connection;
            try
            {
                await connection.RunAsync(url, async (c, item, t) =>
                {
                    delay = 500;
                    await PublishAsync(c, item, t);
                }, ct);
            }
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                Context.ReportStatus(IsPanelBusy(error) ? "naflexdeck.busy" : "naflexdeck.disconnected");
                await EmitAsync("error", new FlowMessage { Payload = error.Message }, ct);
            }
            finally { _connection = null; }
            try { await Task.Delay(delay, ct); }
            catch (OperationCanceledException) { break; }
            delay = Math.Min(8000, delay * 2);
        }
    }

    private static FlowMessage Message(PanelConnection connection, PanelState state, string payload)
        => new()
        {
            Payload = payload,
            Properties = { ["panelSession"] = connection.Session.ToString("N"), ["deviceId"] = state.Device,
                ["profileId"] = state.Profile, ["generation"] = state.Generation }
        };

    private static FlowMessage ThemeMessage(PanelConnection connection, PanelState state) => new()
    {
        Payload = state.Theme,
        Properties = { ["panelSession"] = connection.Session.ToString("N"), ["deviceId"] = state.Device }
    };

    private async Task PublishAsync(PanelConnection connection, object item, CancellationToken ct)
    {
        var state = connection.Snapshot();
        if (state == null) return;
        if (item is PanelStateUpdate update)
        {
            var change = update.State;
            if (update.ReportTheme)
            {
                Context.PublishDebug(new DebugEntry
                {
                    FlowId = Context.FlowId,
                    NodeId = Context.NodeId,
                    NodeTitle = Context.Title,
                    Label = "NaFlexDeck",
                    Topic = "naflexdeck.theme",
                    Payload = change.Theme
                });
                await EmitAsync("theme", ThemeMessage(connection, change), ct);
            }
            if (change.Generation != state.Generation || change.Profile != state.Profile) return;
            if (change.Request == 0 && !change.Ok) await EmitAsync("error", Message(connection, state, change.Error), ct);
            if (!update.ProfileChanged) return;
            Context.ReportStatus(state.Profile);
            await EmitAsync("profile", Message(connection, state, state.Profile), ct);
            if (_profiles.Contains(state.Profile) && connection.IsCurrent(state.Profile, state.Generation))
                await EmitAsync("snapshot", Message(connection, state, state.Profile), ct);
        }
        else if (item is PanelEvent ev && ev.Profile == state.Profile && ev.Generation == state.Generation &&
                 _profiles.Contains(ev.Profile))
            await EmitAsync(ev.Channel, Message(connection, state, ev.Value), ct);
    }

    public override async Task OnInputAsync(string inputPortId, FlowMessage message, CancellationToken ct)
    {
        var connection = _connection;
        var state = connection?.Snapshot();
        var passive = inputPortId is "notifications" or "sources";
        try
        {
            if (connection == null || state == null)
            {
                if (passive)
                    return;

                throw new InvalidOperationException("naflexdeck.disconnected");
            }
            switch (inputPortId)
            {
                case "read":
                    var actual = await connection.RequestAsync(PanelProtocol.Read, null, null, ct);
                    if (connection.IsCurrent(actual.Profile, actual.Generation))
                        await EmitAsync("profile", Message(connection, actual, actual.Profile), ct);
                    break;
                case "select":
                    var target = message.PayloadAsString();
                    if (!state.Profiles.Contains(target)) throw new InvalidDataException("naflexdeck.unknownProfile");
                    await connection.RequestAsync(PanelProtocol.Select, state, target, ct);
                    break;
                case "setTheme":
                    var theme = message.PayloadAsString();
                    if (!PanelProtocol.IsTheme(theme)) throw new InvalidDataException("naflexdeck.unknownTheme");
                    await connection.RequestAsync(PanelProtocol.SetTheme, null, theme, ct);
                    break;
                case "notifications":
                    if (!_profiles.Contains(state.Profile) || !MatchesOrigin(message, connection, state))
                        throw new InvalidOperationException("naflexdeck.staleProfile");
                    var parsed = PanelProtocol.Rows(message.Payload);
                    var rows = parsed.Count > _maxNotifications
                        ? parsed.Take(_maxNotifications).ToArray()
                        : parsed;
                    string[]? onlineSources = null;
                    if (state.Channels.Contains("sources") &&
                        message.Properties.TryGetValue("onlineSources", out var rawSources))
                        onlineSources = PanelProtocol.ParseSources(rawSources, state.Channels.Contains("custom_sources", StringComparer.Ordinal));

                    var notifVersion = Interlocked.Increment(ref _notificationsVersion);
                    await _notificationsGate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        if (notifVersion != Volatile.Read(ref _notificationsVersion))
                            return;

                        if (!ReferenceEquals(_connection, connection) || !connection.IsCurrent(state.Profile, state.Generation))
                            throw new InvalidOperationException("naflexdeck.staleProfile");

                        await connection.WriteNotificationsAsync(state, rows, ct).ConfigureAwait(false);
                        if (onlineSources is not null)
                            await connection.WriteSourcesAsync(state, onlineSources, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        _notificationsGate.Release();
                    }
                    break;
                case "sources":
                    if (!_profiles.Contains(state.Profile) || !MatchesOrigin(message, connection, state))
                        throw new InvalidOperationException("naflexdeck.staleProfile");
                    if (state.Channels.Contains("sources"))
                    {
                        var parsedSources = PanelProtocol.ParseSources(message.Payload, state.Channels.Contains("custom_sources", StringComparer.Ordinal));
                        var srcVersion = Interlocked.Increment(ref _sourcesVersion);
                        await _sourcesGate.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            if (srcVersion != Volatile.Read(ref _sourcesVersion))
                                return;

                            if (!ReferenceEquals(_connection, connection) || !connection.IsCurrent(state.Profile, state.Generation))
                                throw new InvalidOperationException("naflexdeck.staleProfile");

                            await connection.WriteSourcesAsync(state, parsedSources, ct).ConfigureAwait(false);
                        }
                        finally
                        {
                            _sourcesGate.Release();
                        }
                    }
                    break;
                default: throw new InvalidDataException("naflexdeck.unknownPort");
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            await EmitAsync("error", message.WithPayload(ex.Message), ct);
        }
    }

    private static bool IsPanelBusy(Exception error)
    {
        for (Exception? current = error; current != null; current = current.InnerException)
        {
            if (current is HttpRequestException { StatusCode: HttpStatusCode.ServiceUnavailable })
                return true;
            if (current is WebSocketException && current.Message.Contains("503", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool MatchesOrigin(FlowMessage message, PanelConnection connection, PanelState state)
    {
        // Snapshot replies keep the originating session/profile. Independent source updates are local to the active binding.
        if (!message.Properties.TryGetValue("panelSession", out var session)) return true;
        return session?.ToString() == connection.Session.ToString("N") &&
            message.Properties.GetValueOrDefault("deviceId")?.ToString() == state.Device &&
            message.Properties.GetValueOrDefault("profileId")?.ToString() == state.Profile &&
            message.Properties.GetValueOrDefault("generation")?.ToString() == state.Generation.ToString();
    }

    public override Task OnInteractAsync(string action, JsonElement? data, CancellationToken cancellationToken)
        => action switch
        {
            "select" when data is { ValueKind: JsonValueKind.String } =>
                OnInputAsync("select", new FlowMessage { Payload = data.Value.GetString() }, cancellationToken),
            "setTheme" when data is { ValueKind: JsonValueKind.String } =>
                OnInputAsync("setTheme", new FlowMessage { Payload = data.Value.GetString() }, cancellationToken),
            "read" => OnInputAsync("read", new FlowMessage(), cancellationToken),
            _ => throw new ArgumentException("naflexdeck.unknownPort")
        };

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_connection is { } activeConnection)
            await activeConnection.CloseGracefullyAsync().ConfigureAwait(false);
        _lifetime?.Cancel();
        if (_loop != null) await _loop.WaitAsync(cancellationToken);
        _lifetime?.Dispose();
        _loop = null;
        _lifetime = null;
    }

    public override async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None);
}
