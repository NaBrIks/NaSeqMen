// SPDX-License-Identifier: MIT
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Nodes.Conversations;
using NaSeqMen.Nodes.Scripting;

namespace NaSeqMen.Nodes.Antigravity;

internal sealed class ExternalChatAgentNode : NodeBase
{
    internal sealed record AgentSourceInfo(string Id, string Name);

    internal sealed record AgentChatItem(
        string Id,
        string Title,
        string State,
        DateTimeOffset? UpdatedAt,
        DateTimeOffset? OpenedAt,
        string Workspace,
        string Model,
        string ReasoningEffort,
        bool IsPinned,
        string Badge,
        string Prompt);

    internal sealed record ResolvedEndpoint(
        bool Configured,
        bool SchemaUnsupported,
        string? WsUrl,
        string? HttpChatsUrl,
        string? Token,
        string SourceId,
        string SourceName);

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _emitLock = new(1, 1);
    private readonly object _stateGate = new();

    private CancellationTokenSource? _lifetime;
    private Task? _worker;
    private volatile ClientWebSocket? _socket;

    private string? _activeWsUrl;
    private string? _activeHttpBaseUrl;
    private string? _activeToken;
    private string _activeSourceId = "agent";
    private string _activeSourceName = "External Agent";
    private bool _hasLearnedSource;

    private AgentChatItem[]? _cachedItems;
    private ChatRow[]? _lastEmitted;
    private bool? _lastOnline;
    private string? _lastEmittedSourceId;
    private string? _lastStatus;

    public override bool SupportsHotReload => true;

    public override NodeTypeDescriptor Descriptor { get; } = new()
    {
        TypeId = "desktop.chat-agent",
        DisplayName = "External Chat Agent",
        Category = "Notifications",
        Description = "Connects over WebSocket or HTTP (with optional runtime.json discovery) to any external chat agent implementing schemaVersion 1.",
        Color = "#3d6b66",
        SupportsManualTrigger = true,
        Inputs =
        [
            new() { Id = "read", Label = "Read list", Direction = PortDirection.Input, DataType = PortDataType.Event },
            new() { Id = "open", Label = "Open chat", Direction = PortDirection.Input, DataType = PortDataType.String },
            new() { Id = "stop", Label = "Stop chat", Direction = PortDirection.Input, DataType = PortDataType.String },
        ],
        Outputs =
        [
            new() { Id = "notifications", Label = "Notifications", Direction = PortDirection.Output, DataType = PortDataType.Object },
        ],
        Parameters =
        [
            new()
            {
                Key = "runtimeJsonPath",
                Label = "Runtime Discovery File",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = @"%LOCALAPPDATA%\Agent\runtime.json",
                Inline = false,
                Description = "Optional path to a runtime.json file written by the agent (supports %ENV% variables).",
            },
            new()
            {
                Key = "wsUrl",
                Label = "WebSocket URL",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = "ws://127.0.0.1:5077/api/v1/chats/ws",
                Inline = false,
                Description = "Direct WebSocket endpoint used when runtime.json is absent or omitted.",
            },
            new()
            {
                Key = "httpUrl",
                Label = "HTTP Fallback URL",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = "http://127.0.0.1:5077/api/v1/chats",
                Inline = false,
                Description = "Optional REST endpoint for snapshot polling / open fallback when WebSocket is unavailable.",
            },
            new()
            {
                Key = "tokenEnv",
                Label = "Token Environment Variable",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = "AGENT_HUB_TOKEN",
                Inline = false,
                Description = "Optional environment variable containing the Bearer token (overrides token in runtime.json).",
            },
            new()
            {
                Key = "sourceId",
                Label = "Source ID Override",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = "Auto (from agent)",
                Inline = false,
                Description = "Optional explicit source identifier (lowercase letters, digits, '-' or '_').",
            },
            new()
            {
                Key = "activeOnly",
                Label = "Active chats only",
                Kind = ParameterKind.Boolean,
                DefaultValue = false,
                Inline = true,
                Description = "Request only active non-sleeping chats (?activeOnly=true).",
            },
            new()
            {
                Key = "hideWhenOffline",
                Label = "Hide chats when agent is offline",
                Kind = ParameterKind.Boolean,
                DefaultValue = true,
                Inline = true,
                Description = "Clear emitted chats when the agent socket disconnects or runtime.json disappears.",
            },
        ],
    };

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        ResetRuntimeState();
        StartWorker(cancellationToken);
        return Task.CompletedTask;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await StopWorkerAsync().ConfigureAwait(false);
        ResetRuntimeState();
    }

    public override async ValueTask DisposeAsync()
        => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    public override async Task OnParametersUpdatedAsync(CancellationToken cancellationToken)
    {
        await StopWorkerAsync().ConfigureAwait(false);
        ResetRuntimeState();
        StartWorker(cancellationToken);
    }

    public override Task OnManualTriggerAsync(FlowMessage? message, CancellationToken cancellationToken)
        => EmitCachedOrFetchAsync(message ?? new FlowMessage { Topic = "manual" }, cancellationToken);

    public override async Task OnInputAsync(string inputPortId, FlowMessage message, CancellationToken cancellationToken)
    {
        if (inputPortId == "read")
        {
            await EmitCachedOrFetchAsync(message, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (inputPortId is not ("open" or "stop"))
            return;

        string activeSourceId;
        string? httpBase;
        string? token;
        lock (_stateGate)
        {
            activeSourceId = _activeSourceId;
            httpBase = _activeHttpBaseUrl;
            token = _activeToken;
        }

        if (message.Properties.TryGetValue("chatSource", out var srcObj) &&
            srcObj is string targetSrc &&
            !string.Equals(targetSrc, activeSourceId, StringComparison.Ordinal))
            return;

        var id = message.PayloadAsString().Trim();
        if (string.IsNullOrEmpty(id))
            throw new InvalidDataException("desktop.invalid_chat_id");

        var ws = _socket;
        if (ws is { State: WebSocketState.Open })
        {
            var cmdJson = JsonSerializer.Serialize(new { cmd = inputPortId, id });
            var bytes = Encoding.UTF8.GetBytes(cmdJson);
            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    sendCts.CancelAfter(TimeSpan.FromSeconds(5));
                    await ws.SendAsync(bytes, WebSocketMessageType.Text, true, sendCts.Token).ConfigureAwait(false);
                    return;
                }
            }
            finally
            {
                _sendLock.Release();
            }
        }

        if (inputPortId == "open" && !string.IsNullOrWhiteSpace(httpBase))
        {
            var postUrl = $"{httpBase.TrimEnd('/')}/{Uri.EscapeDataString(id)}/open";
            using var req = new HttpRequestMessage(HttpMethod.Post, postUrl);
            if (!string.IsNullOrWhiteSpace(token))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var resp = await SharedHttp.SendAsync(req, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            return;
        }

        throw new InvalidOperationException("desktop.agent_offline");
    }

    private void StartWorker(CancellationToken cancellationToken)
    {
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _lifetime.Token;
        _worker = Task.Run(() => RunLoopAsync(token), CancellationToken.None);
    }

    private async Task StopWorkerAsync()
    {
        if (_lifetime is null)
            return;

        await CloseSocketGracefullyAsync(_socket).ConfigureAwait(false);
        try
        {
            await _lifetime.CancelAsync().ConfigureAwait(false);
            if (_worker is not null)
                await _worker.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        finally
        {
            _lifetime.Dispose();
            _lifetime = null;
            _worker = null;
        }
    }

    private void ResetRuntimeState()
    {
        lock (_stateGate)
        {
            _activeWsUrl = null;
            _activeHttpBaseUrl = null;
            _activeToken = null;
            _activeSourceId = SanitizeSourceId(GetString("sourceId")) ?? "agent";
            _activeSourceName = _activeSourceId;
            _hasLearnedSource = false;
            _cachedItems = null;
            _lastEmitted = null;
            _lastOnline = null;
            _lastEmittedSourceId = null;
        }
        _lastStatus = null;
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var delayMs = 500;
        while (!ct.IsCancellationRequested)
        {
            var resolved = ResolveEndpoint();
            string curId;
            string curName;
            lock (_stateGate)
            {
                _activeWsUrl = resolved.WsUrl;
                _activeHttpBaseUrl = StripQuery(resolved.HttpChatsUrl);
                _activeToken = resolved.Token;
                if (!_hasLearnedSource || resolved.SourceId != "agent")
                {
                    _activeSourceId = resolved.SourceId;
                    _activeSourceName = resolved.SourceName;
                }
                curId = _activeSourceId;
                curName = _activeSourceName;
            }

            if (resolved.SchemaUnsupported)
            {
                ReportStatus("desktop.agent_schema_unsupported");
                await HandleOfflineAsync(curId, curName, ct).ConfigureAwait(false);
            }
            else if (!resolved.Configured)
            {
                var hasRuntimePath = !string.IsNullOrWhiteSpace(GetString("runtimeJsonPath"));
                ReportStatus(hasRuntimePath ? $"desktop.agent_offline|{curName}" : "desktop.agent_unconfigured");
                await HandleOfflineAsync(curId, curName, ct).ConfigureAwait(false);
                delayMs = 1500;
            }
            else if (!string.IsNullOrWhiteSpace(resolved.WsUrl))
            {
                var connected = false;
                try
                {
                    connected = await RunWebSocketSessionAsync(resolved, ct).ConfigureAwait(false);
                    if (connected)
                        delayMs = 500;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // Handled below via offline transition + bounded reconnect backoff.
                }

                if (!ct.IsCancellationRequested)
                {
                    lock (_stateGate)
                    {
                        curId = _activeSourceId;
                        curName = _activeSourceName;
                    }
                    ReportStatus($"desktop.agent_offline|{curName}");
                    await HandleOfflineAsync(curId, curName, ct).ConfigureAwait(false);
                }
            }
            else if (!string.IsNullOrWhiteSpace(resolved.HttpChatsUrl))
            {
                try
                {
                    await PollHttpLoopAsync(resolved, ct).ConfigureAwait(false);
                    delayMs = 500;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    if (!ct.IsCancellationRequested)
                    {
                        lock (_stateGate)
                        {
                            curId = _activeSourceId;
                            curName = _activeSourceName;
                        }
                        ReportStatus($"desktop.agent_offline|{curName}");
                        await HandleOfflineAsync(curId, curName, ct).ConfigureAwait(false);
                    }
                }
            }

            try
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            delayMs = Math.Min(5000, delayMs * 2);
        }
    }

    private async Task<bool> RunWebSocketSessionAsync(ResolvedEndpoint resolved, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
        if (!string.IsNullOrWhiteSpace(resolved.Token))
            ws.Options.SetRequestHeader("Authorization", "Bearer " + resolved.Token);

        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connectCts.CancelAfter(TimeSpan.FromSeconds(5));
            await ws.ConnectAsync(new Uri(ApplyActiveOnly(resolved.WsUrl!, GetBool("activeOnly", false))), connectCts.Token)
                .ConfigureAwait(false);
        }

        _socket = ws;
        var sawMessage = false;
        using var ageCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ageTask = RefreshAgePeriodicallyAsync(ageCts.Token);

        try
        {
            var buffer = new byte[16 * 1024];
            while (!ct.IsCancellationRequested && ws.State is WebSocketState.Open or WebSocketState.CloseSent)
            {
                var jsonText = await ReceiveTextMessageAsync(ws, buffer, ct).ConfigureAwait(false);
                if (jsonText is null)
                    break;

                sawMessage = true;
                await ProcessSnapshotJsonAsync(jsonText, null, resolved, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            await ageCts.CancelAsync().ConfigureAwait(false);
            await CloseSocketGracefullyAsync(ws).ConfigureAwait(false);
            _socket = null;
            await ageTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        return sawMessage;
    }

    private async Task PollHttpLoopAsync(ResolvedEndpoint resolved, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var url = ApplyActiveOnly(resolved.HttpChatsUrl!, GetBool("activeOnly", false));
        do
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(resolved.Token))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolved.Token);

            using var resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var jsonText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            await ProcessSnapshotJsonAsync(jsonText, null, resolved, ct).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
    }

    private async Task RefreshAgePeriodicallyAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                AgentChatItem[]? items;
                string sourceId;
                string sourceName;
                lock (_stateGate)
                {
                    items = _cachedItems;
                    sourceId = _activeSourceId;
                    sourceName = _activeSourceName;
                }
                if (items is not null)
                    await EmitProjectedAsync(items, sourceId, sourceName, null, forceEmit: false, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task EmitCachedOrFetchAsync(FlowMessage request, CancellationToken ct)
    {
        AgentChatItem[]? items;
        string sourceId;
        string sourceName;
        string? httpUrl;
        string? token;
        bool? online;
        lock (_stateGate)
        {
            items = _cachedItems;
            sourceId = _activeSourceId;
            sourceName = _activeSourceName;
            httpUrl = _activeHttpBaseUrl;
            token = _activeToken;
            online = _lastOnline;
        }

        if (online == true && items is not null)
        {
            await EmitProjectedAsync(items, sourceId, sourceName, request, forceEmit: true, ct).ConfigureAwait(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(httpUrl))
        {
            try
            {
                var resolved = ResolveEndpoint();
                var getUrl = ApplyActiveOnly(httpUrl, GetBool("activeOnly", false));
                using var req = new HttpRequestMessage(HttpMethod.Get, getUrl);
                if (!string.IsNullOrWhiteSpace(token))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                await ProcessSnapshotJsonAsync(json, request, resolved, ct).ConfigureAwait(false);
                return;
            }
            catch
            {
                // Fall through to offline emission if hideWhenOffline is enabled.
            }
        }

        var empty = request.WithPayload(ChatRow.Serialize([]));
        empty.Properties["chatSource"] = sourceId;
        empty.Properties["sourceOnline"] = false;
        empty.Properties["sourceName"] = sourceName;
        await EmitAsync("notifications", empty, ct).ConfigureAwait(false);
    }

    private async Task ProcessSnapshotJsonAsync(
        string jsonText,
        FlowMessage? trigger,
        ResolvedEndpoint fallback,
        CancellationToken ct)
    {
        if (!TryParseSnapshot(jsonText, out var schemaVersion, out var source, out var items))
            return;

        if (schemaVersion != 1)
        {
            string curId;
            string curName;
            lock (_stateGate)
            {
                curId = _activeSourceId;
                curName = _activeSourceName;
            }
            ReportStatus("desktop.agent_schema_unsupported");
            await HandleOfflineAsync(curId, curName, ct).ConfigureAwait(false);
            return;
        }

        var overrideId = SanitizeSourceId(GetString("sourceId"));
        var effectiveId = overrideId ?? SanitizeSourceId(source?.Id) ?? fallback.SourceId;
        var effectiveName = !string.IsNullOrWhiteSpace(source?.Name)
            ? source!.Name.Trim()
            : (string.IsNullOrWhiteSpace(fallback.SourceName) ? effectiveId : fallback.SourceName);

        lock (_stateGate)
        {
            _activeSourceId = effectiveId;
            _activeSourceName = effectiveName;
            _hasLearnedSource = true;
            _cachedItems = items;
        }

        ReportStatus($"desktop.agent_connected|{effectiveName}");
        await EmitProjectedAsync(items, effectiveId, effectiveName, trigger, forceEmit: trigger is not null, ct)
            .ConfigureAwait(false);
    }

    private async Task EmitProjectedAsync(
        AgentChatItem[] items,
        string sourceId,
        string sourceName,
        FlowMessage? trigger,
        bool forceEmit,
        CancellationToken ct)
    {
        await _emitLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var rows = ProjectRows(items, sourceId, now);

            var samples = items.Take(5).Select(item => (object)new
            {
                label = $"{ChatRowDraft.ClampUtf8(item.Title, 96)} ({NormalizeState(item.State)})",
                fields = new Dictionary<string, object?>
                {
                    ["Title"] = item.Title,
                    ["State"] = item.State,
                    ["Workspace"] = item.Workspace,
                    ["Model"] = item.Model,
                    ["Badge"] = item.Badge,
                    ["Prompt"] = item.Prompt,
                    ["UpdatedAt"] = item.UpdatedAt?.ToString("u") ?? "",
                },
            }).ToArray();

            string? endpoint;
            lock (_stateGate)
            {
                endpoint = _activeWsUrl ?? _activeHttpBaseUrl;
            }

            PublishWidgetState(new
            {
                online = true,
                sourceId,
                sourceName,
                endpoint,
                total = rows.Length,
                liveSamples = samples,
            });

            bool shouldEmit;
            lock (_stateGate)
            {
                shouldEmit = forceEmit ||
                             _lastOnline != true ||
                             !string.Equals(_lastEmittedSourceId, sourceId, StringComparison.Ordinal) ||
                             _lastEmitted is null ||
                             !_lastEmitted.SequenceEqual(rows);
                if (shouldEmit)
                {
                    _lastEmitted = rows;
                    _lastOnline = true;
                    _lastEmittedSourceId = sourceId;
                }
            }

            if (shouldEmit)
            {
                var outgoing = (trigger ?? new FlowMessage()).WithPayload(ChatRow.Serialize(rows));
                outgoing.Properties["chatSource"] = sourceId;
                outgoing.Properties["sourceOnline"] = true;
                outgoing.Properties["sourceName"] = sourceName;
                await EmitAsync("notifications", outgoing, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _emitLock.Release();
        }
    }

    private async Task HandleOfflineAsync(string sourceId, string sourceName, CancellationToken ct)
    {
        var hideWhenOffline = GetBool("hideWhenOffline", true);
        if (!hideWhenOffline)
            return;

        await _emitLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            bool shouldEmit;
            lock (_stateGate)
            {
                shouldEmit = _lastOnline != false || (_lastEmitted is { Length: > 0 });
                _lastEmitted = [];
                _lastOnline = false;
                _lastEmittedSourceId = sourceId;
                _cachedItems = null;
            }

            PublishWidgetState(new
            {
                online = false,
                sourceId,
                sourceName,
                total = 0,
            });

            if (shouldEmit)
            {
                var outgoing = new FlowMessage().WithPayload(ChatRow.Serialize([]));
                outgoing.Properties["chatSource"] = sourceId;
                outgoing.Properties["sourceOnline"] = false;
                outgoing.Properties["sourceName"] = sourceName;
                await EmitAsync("notifications", outgoing, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _emitLock.Release();
        }
    }

    internal static ChatRow[] ProjectRows(AgentChatItem[] items, string sourceId, DateTimeOffset nowUtc)
    {
        var result = new List<ChatRow>(items.Length);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var id = ChatRowDraft.ClampUtf8(item.Id, 96);
            if (string.IsNullOrEmpty(id) || !seenIds.Add(id))
                continue;

            var title = ChatRowDraft.ClampUtf8(item.Title, 96);
            if (string.IsNullOrEmpty(title))
                title = "(untitled)";

            var detail = ChatRuleBehavior.JoinPartsStatic(
                item.IsPinned ? "★" : null,
                string.IsNullOrWhiteSpace(item.Badge) ? null : item.Badge.Trim(),
                ChatRuleBehavior.FormatAge(item.UpdatedAt, nowUtc));

            result.Add(new ChatRow(
                Id: id,
                Title: title,
                State: NormalizeState(item.State),
                Source: sourceId,
                OpenedAt: item.OpenedAt,
                Model: ChatRowDraft.ClampUtf8(item.Model, 48),
                ReasoningEffort: ChatRowDraft.ClampUtf8(item.ReasoningEffort, 16),
                Context: ChatRowDraft.ClampUtf8(item.Workspace, 64),
                Detail: ChatRowDraft.ClampUtf8(detail, 32),
                Priority: 0));
        }

        return ChatDisplayOrder.Sort(result, r => r.State, r => r.OpenedAt);
    }

    private ResolvedEndpoint ResolveEndpoint()
    {
        var overrideSourceId = SanitizeSourceId(GetString("sourceId"));
        var paramWs = GetString("wsUrl").Trim();
        var paramHttp = GetString("httpUrl").Trim();
        var runtimeParam = GetString("runtimeJsonPath").Trim();

        string? rtWs = null;
        string? rtHttp = null;
        string? rtBase = null;
        string? rtToken = null;
        string? rtSourceId = null;
        string? rtSourceName = null;

        if (!string.IsNullOrWhiteSpace(runtimeParam))
        {
            var expanded = Environment.ExpandEnvironmentVariables(runtimeParam);
            if (File.Exists(expanded))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(expanded));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("schemaVersion", out var svEl) &&
                        svEl.ValueKind == JsonValueKind.Number &&
                        svEl.TryGetInt32(out var sv) &&
                        sv != 1)
                    {
                        var badId = overrideSourceId ?? "agent";
                        return new ResolvedEndpoint(false, true, null, null, null, badId, badId);
                    }

                    rtWs = ReadOptionalString(root, "wsUrl");
                    rtHttp = ReadOptionalString(root, "chatsUrl");
                    rtBase = ReadOptionalString(root, "url");
                    rtToken = ReadOptionalString(root, "token");
                    if (root.TryGetProperty("source", out var srcEl) && srcEl.ValueKind == JsonValueKind.Object)
                    {
                        rtSourceId = SanitizeSourceId(ReadOptionalString(srcEl, "id"));
                        rtSourceName = ReadOptionalString(srcEl, "name");
                    }
                }
                catch
                {
                    // Ignore transient partial file write during agent startup.
                }
            }
        }

        var wsUrl = !string.IsNullOrWhiteSpace(rtWs)
            ? rtWs
            : !string.IsNullOrWhiteSpace(rtBase)
                ? DeriveWsUrlFromBase(rtBase)
                : (!string.IsNullOrWhiteSpace(paramWs) ? paramWs : null);

        var httpUrl = !string.IsNullOrWhiteSpace(rtHttp)
            ? rtHttp
            : !string.IsNullOrWhiteSpace(rtBase)
                ? rtBase.TrimEnd('/') + "/api/v1/chats"
                : !string.IsNullOrWhiteSpace(paramHttp)
                    ? paramHttp
                    : (!string.IsNullOrWhiteSpace(wsUrl) ? DeriveHttpChatsUrlFromWs(wsUrl) : null);

        var tokenEnvName = GetString("tokenEnv").Trim();
        var envToken = tokenEnvName.Length > 0 ? Environment.GetEnvironmentVariable(tokenEnvName) : null;
        var token = !string.IsNullOrWhiteSpace(envToken) ? envToken : rtToken;

        var sourceId = overrideSourceId ?? rtSourceId ?? "agent";
        var sourceName = !string.IsNullOrWhiteSpace(rtSourceName) ? rtSourceName.Trim() : sourceId;
        var configured = !string.IsNullOrWhiteSpace(wsUrl) || !string.IsNullOrWhiteSpace(httpUrl);

        return new ResolvedEndpoint(configured, false, wsUrl, httpUrl, token, sourceId, sourceName);
    }

    internal static bool TryParseSnapshot(
        string jsonText,
        out int schemaVersion,
        out AgentSourceInfo? source,
        out AgentChatItem[] items)
    {
        schemaVersion = 0;
        source = null;
        items = [];
        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (!root.TryGetProperty("schemaVersion", out var svEl) ||
                svEl.ValueKind != JsonValueKind.Number ||
                !svEl.TryGetInt32(out schemaVersion))
                return false;

            if (schemaVersion != 1)
                return true;

            if (root.TryGetProperty("source", out var srcEl) && srcEl.ValueKind == JsonValueKind.Object)
            {
                source = new AgentSourceInfo(
                    ReadOptionalString(srcEl, "id") ?? "",
                    ReadOptionalString(srcEl, "name") ?? "");
            }

            if (!root.TryGetProperty("chats", out var chatsEl) || chatsEl.ValueKind != JsonValueKind.Array)
                return false;

            var list = new List<AgentChatItem>(chatsEl.GetArrayLength());
            foreach (var c in chatsEl.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object)
                    continue;

                list.Add(new AgentChatItem(
                    Id: ReadOptionalString(c, "id") ?? "",
                    Title: ReadOptionalString(c, "title") ?? "",
                    State: ReadOptionalString(c, "state") ?? "attention",
                    UpdatedAt: ReadOptionalDateTimeOffset(c, "updatedAt"),
                    OpenedAt: ReadOptionalDateTimeOffset(c, "openedAt"),
                    Workspace: ReadOptionalString(c, "workspace") ?? "",
                    Model: ReadOptionalString(c, "model") ?? "",
                    ReasoningEffort: ReadOptionalString(c, "reasoningEffort") ?? "",
                    IsPinned: c.TryGetProperty("isPinned", out var pinEl) && pinEl.ValueKind == JsonValueKind.True,
                    Badge: ReadOptionalString(c, "badge") ?? "",
                    Prompt: ReadOptionalString(c, "prompt") ?? ""));
            }

            items = list.ToArray();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<string?> ReceiveTextMessageAsync(ClientWebSocket ws, byte[] buffer, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        for (;;)
        {
            var result = await ws.ReceiveAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;
            if (result.Count > 0)
                ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return result.MessageType == WebSocketMessageType.Text
                    ? Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length)
                    : null;
            }
        }
    }

    private static async Task CloseSocketGracefullyAsync(ClientWebSocket? ws)
    {
        if (ws is null || ws.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            return;

        try
        {
            using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", closeCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Fall back to socket disposal/cancellation.
        }
    }

    internal static string? SanitizeSourceId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim().ToLowerInvariant();
        var sb = new StringBuilder(Math.Min(16, trimmed.Length));
        foreach (var ch in trimmed)
        {
            if (sb.Length >= 16)
                break;
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch is '-' or '_')
                sb.Append(ch);
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    private static string NormalizeState(string? state)
        => state is "working" or "attention" or "ready" or "read" ? state : "attention";

    private static string? ReadOptionalString(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static DateTimeOffset? ReadOptionalDateTimeOffset(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var el) &&
           el.ValueKind == JsonValueKind.String &&
           DateTimeOffset.TryParse(el.GetString(), out var parsed)
            ? parsed
            : null;

    private static string ApplyActiveOnly(string url, bool activeOnly)
    {
        if (!activeOnly || url.Contains("activeOnly=", StringComparison.OrdinalIgnoreCase))
            return url;
        return url + (url.Contains('?') ? "&" : "?") + "activeOnly=true";
    }

    private static string? StripQuery(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;
        var q = url.IndexOf('?');
        return q >= 0 ? url[..q] : url;
    }

    private static string? DeriveWsUrlFromBase(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
            return null;
        var scheme = uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? "wss" : "ws";
        return $"{scheme}://{uri.Authority}{uri.AbsolutePath.TrimEnd('/')}/api/v1/chats/ws";
    }

    private static string? DeriveHttpChatsUrlFromWs(string wsUrl)
    {
        if (!Uri.TryCreate(wsUrl, UriKind.Absolute, out var uri))
            return null;
        var scheme = uri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase) ? "https" : "http";
        var path = uri.AbsolutePath;
        if (path.EndsWith("/ws", StringComparison.OrdinalIgnoreCase))
            path = path[..^3];
        return $"{scheme}://{uri.Authority}{path}";
    }

    private void ReportStatus(string status)
    {
        if (Interlocked.Exchange(ref _lastStatus, status) != status)
            Context.ReportStatus(status);
    }
}
