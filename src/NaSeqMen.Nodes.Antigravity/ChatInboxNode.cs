// SPDX-License-Identifier: MIT
using System.IO;
using System.Text;
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Nodes.Conversations;
using NaSeqMen.Nodes.Scripting;

namespace NaSeqMen.Nodes.Antigravity;

internal sealed record ChatRow(
    string Id,
    string Title,
    string State,
    string Source,
    DateTimeOffset? OpenedAt = null,
    string Model = "",
    string ReasoningEffort = "",
    string Context = "",
    string Detail = "",
    int Priority = 0)
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static JsonElement Serialize(ChatRow[] rows) => JsonSerializer.SerializeToElement(rows, JsonOptions);
}

internal sealed class ChatInboxNode : NodeBase
{
    internal const string DefaultRulesScript = """
        public class InboxRules : ChatInboxBehavior
        {
            public override void Evaluate()
            {
                var ordered = Items
                    .OrderBy(r => StateRank(r.State))
                    .ThenByDescending(r => r.Priority)
                    .ThenByDescending(r => r.State == "read" ? r.OpenedAt : null)
                    .ToList();
                Items.Clear();
                Items.AddRange(ordered);
            }
        }
        """;

    private readonly object _sync = new();
    private readonly SemaphoreSlim _rebuildSerial = new(1, 1);
    private readonly Dictionary<string, ChatRow[]> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _online = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sourceNames = new(StringComparer.Ordinal);
    private readonly ScriptRuleEngine<ChatInboxBehavior> _ruleEngine = new(DefaultRulesScript);
    private readonly Dictionary<string, object?> _scriptState = new(StringComparer.Ordinal);
    private ChatRow[] _ordered = [];
    private string? _lastStatus;

    public override bool SupportsHotReload => true;

    public override NodeTypeDescriptor Descriptor { get; } = new()
    {
        TypeId = "desktop.chat-inbox",
        DisplayName = "Desktop Chat Inbox",
        Category = "Notifications",
        Description = "Combines recent notifications and routes the selected item to its source.",
        Color = "#465972",
        SupportsManualTrigger = true,
        Inputs =
        [
            new() { Id = "snapshot", Label = "Source snapshot", Direction = PortDirection.Input, DataType = PortDataType.Object },
            new() { Id = "open", Label = "Open", Direction = PortDirection.Input, DataType = PortDataType.String },
            new() { Id = "read", Label = "Get chat list", Direction = PortDirection.Input, DataType = PortDataType.Event },
        ],
        Outputs =
        [
            new() { Id = "notifications", Label = "Notifications", Direction = PortDirection.Output, DataType = PortDataType.Object },
            new() { Id = "open", Label = "Open at source", Direction = PortDirection.Output, DataType = PortDataType.String },
            new() { Id = "list", Label = "Chat list", Direction = PortDirection.Output, DataType = PortDataType.Object },
            new() { Id = "sources", Label = "Online sources", Direction = PortDirection.Output, DataType = PortDataType.Object },
        ],
        Parameters =
        [
            new()
            {
                Key = "rulesScript",
                Label = "Inbox Sort & Filter Rules (C#)",
                Kind = ParameterKind.Multiline,
                DefaultValue = DefaultRulesScript,
                Inline = false,
                Description = "Unity-style class inheriting ChatInboxBehavior to filter, prioritize, and sort combined chats without rebuild.",
            },
        ],
    };

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _scriptState.Clear();
        _ruleEngine.TryUpdateScript(GetString("rulesScript", DefaultRulesScript), out _, cancellationToken);
        return Task.CompletedTask;
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _sources.Clear();
            _online.Clear();
            _sourceNames.Clear();
            _ordered = [];
            _scriptState.Clear();
        }
        _lastStatus = null;
        return Task.CompletedTask;
    }

    public override async Task OnParametersUpdatedAsync(CancellationToken cancellationToken)
    {
        var compiled = _ruleEngine.TryUpdateScript(GetString("rulesScript", DefaultRulesScript), out var compileError, cancellationToken);
        if (!compiled)
        {
            ReportStatus("desktop.rules_compile_error");
            PublishInboxWidgetState([], GetOnlineSnapshot(), compileError);
            return;
        }

        await RebuildAndEmitAsync(null, cancellationToken).ConfigureAwait(false);
    }

    public override async Task OnInputAsync(string port, FlowMessage message, CancellationToken cancellationToken)
    {
        if (port == "read")
        {
            await OnManualTriggerAsync(message, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (port == "snapshot")
        {
            if (message.Properties.GetValueOrDefault("chatSource") is not string rawSource ||
                !IsValidSourceId(rawSource))
                throw new InvalidDataException("chats.unknown_source");
            var source = rawSource.Trim();

            var rawRows = message.Payload is JsonElement { ValueKind: JsonValueKind.Array } json
                ? json.Deserialize<ChatRow[]>(ChatRow.JsonOptions) ?? []
                : throw new InvalidDataException("chats.invalid_snapshot");

            var normalized = new ChatRow[rawRows.Length];
            for (var i = 0; i < rawRows.Length; i++)
            {
                var row = rawRows[i];
                if (row is null || string.IsNullOrEmpty(row.Id) || string.IsNullOrEmpty(row.Title) ||
                    Encoding.UTF8.GetByteCount(row.Id) > 96 || Encoding.UTF8.GetByteCount(row.Title) > 96 ||
                    Encoding.UTF8.GetByteCount(row.Model ?? "") > 48 || (row.Model ?? "").Any(char.IsControl) ||
                    Encoding.UTF8.GetByteCount(row.ReasoningEffort ?? "") > 16 || (row.ReasoningEffort ?? "").Any(char.IsControl) ||
                    Encoding.UTF8.GetByteCount(row.Context ?? "") > 64 || (row.Context ?? "").Any(char.IsControl) ||
                    Encoding.UTF8.GetByteCount(row.Detail ?? "") > 32 || (row.Detail ?? "").Any(char.IsControl) ||
                    row.State is not ("ready" or "attention" or "working" or "read"))
                    throw new InvalidDataException("chats.invalid_snapshot");

                normalized[i] = row with
                {
                    Source = source,
                    Model = row.Model ?? "",
                    ReasoningEffort = row.ReasoningEffort ?? "",
                    Context = row.Context ?? "",
                    Detail = row.Detail ?? "",
                };
            }

            var isOnline = ParseSourceOnline(message.Properties);
            var sourceName = message.Properties.GetValueOrDefault("sourceName") as string;

            lock (_sync)
            {
                _online[source] = isOnline;
                _sources[source] = isOnline ? normalized : [];
                if (!string.IsNullOrWhiteSpace(sourceName))
                    _sourceNames[source] = sourceName.Trim();
            }

            await RebuildAndEmitAsync(message, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (port != "open") return;
        var id = message.PayloadAsString();
        ChatRow? selected;
        lock (_sync) selected = _ordered.FirstOrDefault(row => row.Id == id);
        if (selected is null) throw new InvalidOperationException("chats.notification_unavailable");
        var opening = message.WithPayload(id);
        opening.Properties["chatSource"] = selected.Source;
        await EmitAsync("open", opening, cancellationToken).ConfigureAwait(false);
    }

    private async Task RebuildAndEmitAsync(FlowMessage? triggerMessage, CancellationToken cancellationToken)
    {
        await _rebuildSerial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
        List<ChatWireRow> candidates;
        string[] onlineKeys;
        Dictionary<string, bool> onlineSnapshot;
        Dictionary<string, string> sourceNamesSnapshot;

        lock (_sync)
        {
            candidates = _sources.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .SelectMany(pair => pair.Value.Select((row, position) => (row, position)))
                .OrderBy(entry => entry.position)
                .Select(entry => entry.row)
                .DistinctBy(row => row.Id)
                .Select(row => new ChatWireRow(
                    row.Id,
                    row.Title,
                    row.State,
                    row.Source,
                    row.OpenedAt,
                    row.Model,
                    row.ReasoningEffort,
                    row.Context,
                    row.Detail,
                    row.Priority))
                .ToList();

            onlineKeys = GetOnlineSourceKeysLocked();
            onlineSnapshot = new Dictionary<string, bool>(_online, StringComparer.Ordinal);
            sourceNamesSnapshot = new Dictionary<string, string>(_sourceNames, StringComparer.Ordinal);
        }

        var behavior = new ChatInboxBehavior();
        behavior.Initialize(candidates, onlineKeys, _scriptState);
        try
        {
            await _ruleEngine.EvaluateAsync(behavior, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Keep unsorted fallback order if script throws at runtime.
            candidates = ChatDisplayOrder.Sort(candidates, r => r.State, r => r.OpenedAt).ToList();
        }

        var ordered = candidates
            .Where(r => !string.IsNullOrEmpty(r.Id) && !string.IsNullOrEmpty(r.Title))
            .Select(r => new ChatRow(
                r.Id,
                r.Title,
                r.State is "attention" or "working" or "ready" or "read" ? r.State : "attention",
                r.Source,
                r.OpenedAt,
                r.Model,
                r.ReasoningEffort,
                r.Context,
                r.Detail,
                r.Priority))
            .ToArray();

        lock (_sync)
        {
            _ordered = ordered;
        }

        var statusText = _ruleEngine.LastCompileError is not null
            ? "desktop.rules_compile_error"
            : BuildOnlineStatusKey(onlineKeys, sourceNamesSnapshot);

        var outgoing = (triggerMessage ?? new FlowMessage()).WithPayload(SerializeList(ordered));
        outgoing.Properties["onlineSources"] = onlineKeys;

        var sourcesPayload = JsonSerializer.SerializeToElement(new
        {
            online = onlineKeys,
            sources = onlineSnapshot,
        });
        var sourcesOutgoing = new FlowMessage().WithPayload(sourcesPayload);
        sourcesOutgoing.Properties["onlineSources"] = onlineKeys;

        ReportStatus(statusText);
        PublishInboxWidgetState(ordered, onlineKeys, _ruleEngine.LastCompileError);

        await Task.WhenAll(
            EmitAsync("notifications", outgoing, cancellationToken),
            EmitAsync("sources", sourcesOutgoing, cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            _rebuildSerial.Release();
        }
    }

    private string[] GetOnlineSnapshot()
    {
        lock (_sync) return GetOnlineSourceKeysLocked();
    }

    private void PublishInboxWidgetState(ChatRow[] ordered, string[] onlineKeys, string? compileError)
    {
        var samples = ordered.Take(5).Select(r => (object)new
        {
            label = $"{r.Title} ({r.Source} · {r.State})",
            fields = new Dictionary<string, object?>
            {
                ["Title"] = r.Title,
                ["Source"] = r.Source,
                ["State"] = r.State,
                ["Context"] = r.Context,
                ["Detail"] = r.Detail,
                ["Priority"] = r.Priority,
                ["OpenedAt"] = r.OpenedAt?.ToString("u") ?? "",
            },
        }).ToArray();

        PublishWidgetState(new
        {
            baseClass = nameof(ChatInboxBehavior),
            compileError,
            onlineSources = onlineKeys,
            total = ordered.Length,
            liveSamples = samples,
        });
    }

    public override Task OnManualTriggerAsync(FlowMessage? message, CancellationToken cancellationToken)
    {
        ChatRow[] rows;
        string[] onlineKeys;
        lock (_sync)
        {
            rows = _ordered;
            onlineKeys = GetOnlineSourceKeysLocked();
        }
        var outgoing = (message ?? new FlowMessage()).WithPayload(SerializeList(rows));
        outgoing.Properties["onlineSources"] = onlineKeys;
        return EmitAsync("list", outgoing, cancellationToken);
    }

    private string[] GetOnlineSourceKeysLocked()
        => _online
            .Where(kv => kv.Value)
            .Select(kv => kv.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();

    private static bool IsValidSourceId(string? value)
        => !string.IsNullOrWhiteSpace(value) &&
           value.Trim() is { Length: >= 1 and <= 16 } trimmed &&
           trimmed.All(ch => !char.IsControl(ch) && !char.IsWhiteSpace(ch));

    private static string BuildOnlineStatusKey(string[] onlineKeys, Dictionary<string, string> sourceNames)
    {
        if (onlineKeys.Length == 0)
            return "desktop.sources_offline";

        var labels = onlineKeys.Select(k => k switch
        {
            "codex" => "Codex",
            "antigravity" => "Antigravity",
            "claude" => "Claude",
            _ => sourceNames.TryGetValue(k, out var name) && !string.IsNullOrWhiteSpace(name) ? name : k.ToUpperInvariant(),
        });
        return "desktop.sources_online|" + string.Join(", ", labels);
    }

    private static bool ParseSourceOnline(IDictionary<string, object?> props)
    {
        if (!props.TryGetValue("sourceOnline", out var raw) || raw is null)
            return true;

        return raw switch
        {
            bool b => b,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            string s when bool.TryParse(s, out var parsed) => parsed,
            _ => true,
        };
    }

    private void ReportStatus(string status)
    {
        if (Interlocked.Exchange(ref _lastStatus, status) != status)
            Context.ReportStatus(status);
    }

    private static JsonElement SerializeList(ChatRow[] rows) => JsonSerializer.SerializeToElement(rows.Select(row => new
    {
        id = row.Id,
        title = row.Title,
        state = row.State,
        source = row.Source,
        model = row.Model,
        reasoningEffort = row.ReasoningEffort,
        context = row.Context,
        detail = row.Detail,
        priority = row.Priority,
    }));
}
