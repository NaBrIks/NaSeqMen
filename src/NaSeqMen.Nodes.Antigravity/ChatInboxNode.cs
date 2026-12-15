// SPDX-License-Identifier: MIT
using System.IO;
using System.Text;
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Nodes.Antigravity;

internal sealed record ChatRow(string Id, string Title, string State, string Source, DateTimeOffset? OpenedAt = null,
    string Model = "", string ReasoningEffort = "")
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static JsonElement Serialize(ChatRow[] rows) => JsonSerializer.SerializeToElement(rows, JsonOptions);
}

internal sealed class ChatInboxNode : NodeBase
{
    private readonly object _sync = new();
    private readonly Dictionary<string, ChatRow[]> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _online = new(StringComparer.Ordinal);
    private ChatRow[] _ordered = [];
    private string? _lastStatus;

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
    };

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _sources.Clear();
            _online.Clear();
            _ordered = [];
        }
        _lastStatus = null;
        return Task.CompletedTask;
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
            if (message.Properties.GetValueOrDefault("chatSource") is not string source ||
                source is not ("codex" or "antigravity" or "claude"))
                throw new InvalidDataException("chats.unknown_source");

            var rows = message.Payload is JsonElement { ValueKind: JsonValueKind.Array } json
                ? json.Deserialize<ChatRow[]>(ChatRow.JsonOptions) ?? []
                : throw new InvalidDataException("chats.invalid_snapshot");
            if (rows.Any(row => row is null || string.IsNullOrEmpty(row.Id) || string.IsNullOrEmpty(row.Title) ||
                Encoding.UTF8.GetByteCount(row.Id) > 96 || Encoding.UTF8.GetByteCount(row.Title) > 96 ||
                row.Model is null || Encoding.UTF8.GetByteCount(row.Model) > 48 || row.Model.Any(char.IsControl) ||
                row.ReasoningEffort is null || Encoding.UTF8.GetByteCount(row.ReasoningEffort) > 16 ||
                row.ReasoningEffort.Any(char.IsControl) ||
                row.State is not ("ready" or "attention" or "working" or "read")))
                throw new InvalidDataException("chats.invalid_snapshot");

            var isOnline = ParseSourceOnline(message.Properties);

            FlowMessage outgoing;
            FlowMessage sourcesOutgoing;
            string statusText;
            lock (_sync)
            {
                _online[source] = isOnline;
                _sources[source] = isOnline
                    ? rows.Select(row => row with { Source = source }).ToArray()
                    : [];

                var candidates = _sources.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .SelectMany(pair => pair.Value.Select((row, position) => (row, position)))
                    .OrderBy(entry => entry.position)
                    .Select(entry => entry.row)
                    .DistinctBy(row => row.Id);
                _ordered = ChatDisplayOrder.Sort(candidates, row => row.State, row => row.OpenedAt);

                var onlineKeys = GetOnlineSourceKeysLocked();
                statusText = BuildOnlineStatusKey(onlineKeys);

                outgoing = message.WithPayload(SerializeList(_ordered));
                outgoing.Properties["onlineSources"] = onlineKeys;

                var sourcesPayload = JsonSerializer.SerializeToElement(new
                {
                    online = onlineKeys,
                    sources = new Dictionary<string, bool>(_online, StringComparer.Ordinal),
                });
                sourcesOutgoing = (new FlowMessage()).WithPayload(sourcesPayload);
                sourcesOutgoing.Properties["onlineSources"] = onlineKeys;
            }

            ReportStatus(statusText);
            await Task.WhenAll(
                EmitAsync("notifications", outgoing, cancellationToken),
                EmitAsync("sources", sourcesOutgoing, cancellationToken)).ConfigureAwait(false);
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

    private static string BuildOnlineStatusKey(string[] onlineKeys)
    {
        if (onlineKeys.Length == 0)
            return "desktop.sources_offline";

        var labels = onlineKeys.Select(static k => k switch
        {
            "codex" => "Codex",
            "antigravity" => "Antigravity",
            "claude" => "Claude",
            _ => k,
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
        id = row.Id, title = row.Title, state = row.State, source = row.Source,
        model = row.Model, reasoningEffort = row.ReasoningEffort
    }));
}
