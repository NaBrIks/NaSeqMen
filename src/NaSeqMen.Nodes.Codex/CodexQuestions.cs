// SPDX-License-Identifier: MIT
using System.Text.Json;

namespace NaSeqMen.Nodes.Codex;

internal static class CodexQuestions
{
    private const string Tool = "request_user_input_async";
    private const string ReplyStart = "<send_user_message_question_reply>";
    private const string ReplyEnd = "</send_user_message_question_reply>";
    private const string CurrentTurnItems = """
        SELECT item_type, item_id, item_json FROM history.thread_items
        WHERE thread_id = ?1 AND turn_id = ?2 AND (
            (item_type = 'agentMessage' AND substr(item_id, 1, 5) = 'call_') OR
            (item_type = 'userMessage' AND instr(item_json, 'send_user_message_question_reply') > 0))
        ORDER BY rollout_ordinal
        """;

    internal static bool IsPending(ReadOnlySqlite db, Guid threadId, string turnId, CancellationToken ct)
    {
        var outstanding = new HashSet<(string CallId, int Index)>();
        using var items = db.Prepare(CurrentTurnItems);
        items.BindText(1, threadId.ToString("D"));
        items.BindText(2, turnId);
        while (items.MoveNext())
        {
            ct.ThrowIfCancellationRequested();
            using var document = JsonDocument.Parse(items.Text(2));
            var item = document.RootElement;
            if (items.Text(0) == "agentMessage")
            {
                if (item.TryGetProperty("delivery", out var delivery) && delivery.ValueKind == JsonValueKind.String &&
                    delivery.ValueEquals("async") &&
                    item.TryGetProperty("questions", out var questions) && questions.ValueKind == JsonValueKind.Array)
                {
                    var callId = items.Text(1);
                    for (var index = 0; index < questions.GetArrayLength(); index++)
                        outstanding.Add((callId, index));
                }
            }
            else if (outstanding.Count != 0 && item.TryGetProperty("content", out var content) &&
                     content.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in content.EnumerateArray())
                    if (part.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
                        ApplyReply(value.GetString()!, outstanding);
            }
        }
        return outstanding.Count > 0;
    }

    private static void ApplyReply(string text, HashSet<(string CallId, int Index)> outstanding)
    {
        var message = text.AsMemory().Trim();
        if (!message.Span.StartsWith(ReplyStart, StringComparison.Ordinal) ||
            !message.Span.EndsWith(ReplyEnd, StringComparison.Ordinal)) return;
        try
        {
            using var answers = JsonDocument.Parse(message[ReplyStart.Length..^ReplyEnd.Length]);
            if (answers.RootElement.ValueKind != JsonValueKind.Array) return;
            foreach (var answer in answers.RootElement.EnumerateArray())
            {
                if (answer.ValueKind != JsonValueKind.Object || !answer.TryGetProperty("questionItemId", out var key) ||
                    key.ValueKind != JsonValueKind.String || !answer.TryGetProperty("answer", out var response) ||
                    response.ValueKind != JsonValueKind.String) continue;
                using var id = JsonDocument.Parse(key.GetString()!);
                var parts = id.RootElement;
                if (parts.ValueKind == JsonValueKind.Array && parts.GetArrayLength() == 3 &&
                    parts[0].ValueKind == JsonValueKind.String && parts[0].ValueEquals(Tool) &&
                    parts[1].ValueKind == JsonValueKind.String && parts[2].ValueKind == JsonValueKind.Number &&
                    parts[2].TryGetInt32(out var index))
                    outstanding.Remove((parts[1].GetString()!, index));
            }
        }
        catch (JsonException) { } // A user message can contain the delimiter as ordinary text.
    }
}
