// SPDX-License-Identifier: MIT
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NaSeqMen.Nodes.Codex;

internal sealed record ChatNotification(string Id, string Title, string State, Guid ThreadId, string TurnId,
    bool? DesktopUnread = null, DateTimeOffset? OpenedAt = null, bool AwaitingAnswer = false,
    string Model = "", string ReasoningEffort = "");

internal static class CodexDesktopSource
{
    private const string SnapshotSql = """
        SELECT t.id, COALESCE(NULLIF(trim(t.name), ''), NULLIF(trim(t.title), '')), u.turn_id, u.status,
          EXISTS (SELECT 1 FROM history.thread_items AS i
                  WHERE i.thread_id = u.thread_id AND i.turn_id = u.turn_id
                    AND i.item_type = 'agentMessage' AND substr(i.item_id, 1, 5) = 'call_'
                    AND instr(i.item_json, '"delivery"') > 0),
          t.model, t.reasoning_effort
        FROM threads AS t
        JOIN history.thread_turns AS u ON u.thread_id = t.id AND u.rollout_ordinal = (
            SELECT max(latest.rollout_ordinal) FROM history.thread_turns AS latest WHERE latest.thread_id = t.id
        )
        WHERE t.archived = 0 AND t.source = 'vscode' AND t.originator = 'Codex Desktop'
          AND t.attached_thread_parent_id IS NULL
          AND COALESCE(NULLIF(trim(t.name), ''), NULLIF(trim(t.title), '')) IS NOT NULL
          AND u.turn_id <> '' AND u.status IN ('inProgress', 'completed', 'failed', 'interrupted')
        ORDER BY t.recency_at_ms DESC, t.id
        """;

    internal static ChatNotification[] Read(CancellationToken cancellationToken)
    {
        var root = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(root))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        if (!Path.IsPathFullyQualified(root))
            throw new IOException("CODEX_HOME must be an absolute path.");

        var unread = DesktopUnread(root);
        using var db = new ReadOnlySqlite(Path.Combine(root, "state_5.sqlite"));
        db.AttachHistory(Path.Combine(root, "thread_history_1.sqlite"));
        var notifications = new List<ChatNotification>();
        using var cursor = db.Prepare(SnapshotSql);
        while (cursor.MoveNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(cursor.Text(0), "D", out var threadId))
                continue;

            var title = DisplayText(cursor.Text(1), 96);
            var turnId = cursor.Text(2);
            var state = cursor.Text(3) switch
            {
                "inProgress" => "working",
                "completed" => "ready",
                _ => "attention"
            };
            var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{threadId:D}/{turnId}")));
            var awaitingAnswer = state == "working" && cursor.Text(4) == "1" &&
                CodexQuestions.IsPending(db, threadId, turnId, cancellationToken);
            notifications.Add(new ChatNotification(id, title, state, threadId, turnId, unread?.Contains(threadId),
                AwaitingAnswer: awaitingAnswer,
                Model: DisplayText(cursor.Text(5).Trim(), 48),
                ReasoningEffort: DisplayText(cursor.Text(6).Trim(), 16)));
        }
        return notifications.ToArray();
    }

    internal static string ThreadUri(Guid id) => $"codex://threads/{id:D}";

    // Desktop's mark is per thread. Use it only when the local account and local host are unambiguous.
    private static HashSet<Guid>? DesktopUnread(string root)
    {
        var path = Path.Combine(root, ".codex-global-state.sqlite");
        if (!File.Exists(path)) return null;
        using var db = new ReadOnlySqlite(path);
        using var query = db.Prepare("SELECT value FROM settings WHERE scope='global' AND key='electron-thread-read-state-v1'");
        if (!query.MoveNext()) return null;
        using var json = JsonDocument.Parse(query.Text(0));
        var state = json.RootElement;
        if (!state.TryGetProperty("version", out var version) || version.GetInt32() != 1 ||
            !state.TryGetProperty("unreadByIdentity", out var identities) || identities.ValueKind != JsonValueKind.Object)
            return null;
        var accounts = identities.EnumerateObject().Take(2).ToArray();
        if (accounts.Length != 1 || accounts[0].Value.ValueKind != JsonValueKind.Object) return null;
        var local = accounts[0].Value.EnumerateObject()
            .Where(x => x.Name.StartsWith("local:", StringComparison.Ordinal)).Take(2).ToArray();
        if (local.Length != 1 || local[0].Value.ValueKind != JsonValueKind.Array) return null;
        var result = new HashSet<Guid>();
        foreach (var id in local[0].Value.EnumerateArray())
        {
            if (id.ValueKind != JsonValueKind.String || !Guid.TryParseExact(id.GetString(), "D", out var guid)) return null;
            result.Add(guid);
        }
        return result;
    }

    private static string DisplayText(string text, int maxBytes)
    {
        var result = new StringBuilder(Math.Min(text.Length, maxBytes));
        var bytes = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > maxBytes)
                break;
            result.Append(Rune.IsControl(rune) ? " " : rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }
        return result.ToString();
    }
}
