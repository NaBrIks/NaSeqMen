// SPDX-License-Identifier: MIT
using System.Text;
using System.IO;
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Nodes.Antigravity;

internal sealed record ChatRow(string Id, string Title, string State, string Source, DateTimeOffset? OpenedAt = null)
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static JsonElement Serialize(ChatRow[] rows) => JsonSerializer.SerializeToElement(rows, JsonOptions);
}

internal sealed class ChatInboxNode : NodeBase
{
    private readonly object _sync = new();
    private readonly Dictionary<string, ChatRow[]> _sources = new(StringComparer.Ordinal);
    private ChatRow[] _ordered = [];

    public override NodeTypeDescriptor Descriptor { get; } = new()
    {
        TypeId = "desktop.chat-inbox",
        DisplayName = "Desktop Chat Inbox",
        Category = "Notifications",
        Description = "Combines recent notifications and routes the selected item to its source.",
        Color = "#465972",
        Inputs =
        [
            new() { Id = "snapshot", Label = "Source snapshot", Direction = PortDirection.Input, DataType = PortDataType.Object },
            new() { Id = "open", Label = "Open", Direction = PortDirection.Input, DataType = PortDataType.String },
        ],
        Outputs =
        [
            new() { Id = "notifications", Label = "Notifications", Direction = PortDirection.Output, DataType = PortDataType.Object },
            new() { Id = "open", Label = "Open at source", Direction = PortDirection.Output, DataType = PortDataType.String },
        ],
    };

    public override Task OnInputAsync(string port, FlowMessage message, CancellationToken cancellationToken)
    {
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
                row.State is not ("ready" or "attention" or "working" or "read")))
                throw new InvalidDataException("chats.invalid_snapshot");

            FlowMessage outgoing;
            lock (_sync)
            {
                _sources[source] = rows.Select(row => row with { Source = source }).ToArray();
                var candidates = _sources.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .SelectMany(pair => pair.Value.Select((row, position) => (row, position)))
                    .OrderBy(entry => entry.position)
                    .Select(entry => entry.row)
                    .DistinctBy(row => row.Id);
                _ordered = ChatDisplayOrder.Sort(candidates, row => row.State, row => row.OpenedAt);
                var payload = JsonSerializer.SerializeToElement(_ordered.Select(row => new
                {
                    id = row.Id, title = row.Title, state = row.State, source = row.Source
                }));
                outgoing = message.WithPayload(payload);
            }
            return EmitAsync("notifications", outgoing, cancellationToken);
        }

        if (port != "open") return Task.CompletedTask;
        var id = message.PayloadAsString();
        ChatRow? selected;
        lock (_sync) selected = _ordered.FirstOrDefault(row => row.Id == id);
        if (selected is null) throw new InvalidOperationException("chats.notification_unavailable");
        var opening = message.WithPayload(id);
        opening.Properties["chatSource"] = selected.Source;
        return EmitAsync("open", opening, cancellationToken);
    }
}
