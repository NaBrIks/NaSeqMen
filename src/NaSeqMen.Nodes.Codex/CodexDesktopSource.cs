// SPDX-License-Identifier: MIT
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Nodes.Codex;

internal sealed record ChatNotification(string Id, string Title, string State, Guid ThreadId, string TurnId,
    bool? DesktopUnread = null, DateTimeOffset? OpenedAt = null, bool AwaitingAnswer = false,
    string Model = "", string ReasoningEffort = "", DateTimeOffset? RecencyAt = null,
    string RawStatus = "", string WorkspaceName = "", string WorkspacePath = "", string GitBranch = "",
    long TokensUsed = 0, bool IsPinned = false, DateTimeOffset? TurnCompletedAt = null,
    string Context = "", string Detail = "", int Priority = 0);

internal static class CodexDesktopSource
{
    private const string ThreadItemsProbeSql = """
        EXISTS (SELECT 1 FROM history.thread_items AS i
                WHERE i.thread_id = u.thread_id AND i.turn_id = u.turn_id
                  AND i.item_type = 'agentMessage' AND substr(i.item_id, 1, 5) = 'call_'
                  AND instr(i.item_json, '"delivery"') > 0)
        """;

    internal static string DefaultDataDirectory()
    {
        string? unused = null;
        return DesktopProcessProbe.ResolveDataDirectory(null, null, ref unused, "CODEX_HOME", ".codex");
    }

    internal static ChatNotification[] Read(CancellationToken cancellationToken)
        => Read(null, cancellationToken);

    internal static ChatNotification[] Read(string? dataDirectory, CancellationToken cancellationToken)
    {
        var root = string.IsNullOrWhiteSpace(dataDirectory) ? DefaultDataDirectory() : dataDirectory.Trim();
        if (!Path.IsPathFullyQualified(root))
            throw new IOException("CODEX_HOME must be an absolute path.");
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Codex data directory not found: '{root}'.");

        var stateFiles = ReadOnlySqlite.FindVersionedFiles(root, "state_", ".sqlite", "state.sqlite");
        var historyFiles = ReadOnlySqlite.FindVersionedFiles(root, "thread_history_", ".sqlite", "thread_history.sqlite");

        if (stateFiles.Count == 0 || historyFiles.Count == 0)
            throw new FileNotFoundException($"Codex SQLite database files not found in '{root}'.");

        var unread = DesktopUnread(root);

        foreach (var statePath in stateFiles)
        {
            foreach (var historyPath in historyFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TryReadPair(statePath, historyPath, unread, cancellationToken, out var rows))
                    return rows;
            }
        }

        throw new SqliteSchemaException(
            "codex.schema_unsupported",
            $"No compatible state/thread_history SQLite schema found in '{root}'.");
    }

    private static bool TryReadPair(
        string statePath,
        string historyPath,
        HashSet<Guid>? unread,
        CancellationToken cancellationToken,
        out ChatNotification[] rows)
    {
        rows = [];
        try
        {
            using var db = new ReadOnlySqlite(statePath);
            if (!db.HasTable("threads"))
                return false;

            var tCols = db.GetColumns("threads");
            if (!tCols.Contains("id") || (!tCols.Contains("name") && !tCols.Contains("title")))
                return false;

            db.AttachHistory(historyPath);
            if (!db.HasTable("thread_turns", "history"))
                return false;

            var uCols = db.GetColumns("thread_turns", "history");
            if (!uCols.Contains("thread_id") || !uCols.Contains("turn_id") || !uCols.Contains("status"))
                return false;

            var hasQuestionProbe = false;
            if (db.HasTable("thread_items", "history"))
            {
                var itemCols = db.GetColumns("thread_items", "history");
                hasQuestionProbe = itemCols.Contains("thread_id") &&
                                   itemCols.Contains("turn_id") &&
                                   itemCols.Contains("item_type") &&
                                   itemCols.Contains("item_id") &&
                                   itemCols.Contains("item_json");
            }

            var (sql, recencyInMilliseconds) = BuildSnapshotSql(tCols, uCols, hasQuestionProbe);
            var notifications = new List<ChatNotification>();
            using var cursor = db.Prepare(sql);
            while (cursor.MoveNext())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Guid.TryParseExact(cursor.Text(0), "D", out var threadId))
                    continue;

                var title = DisplayText(cursor.Text(1), 96);
                if (string.IsNullOrWhiteSpace(title))
                    continue;

                var rawStatus = cursor.Text(3);
                var turnId = cursor.Text(2);
                var state = rawStatus switch
                {
                    "inProgress" => "working",
                    "completed" => "ready",
                    _ => "attention"
                };
                var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{threadId:D}/{turnId}")));
                var awaitingAnswer = state == "working" && hasQuestionProbe && cursor.Text(4) == "1" &&
                    CodexQuestions.IsPending(db, threadId, turnId, cancellationToken);
                var recencyAt = ParseUnixTimestamp(cursor.Text(7), recencyInMilliseconds);
                var (workspaceName, workspacePath) = ExtractWorkspace(cursor.Text(8));
                var gitBranch = DisplayText(cursor.Text(9).Trim(), 32);
                var tokensUsed = long.TryParse(cursor.Text(10), NumberStyles.Integer, CultureInfo.InvariantCulture, out var tok) ? tok : 0L;
                var isPinned = cursor.Text(11) == "1";
                var turnCompletedAt = ParseUnixTimestamp(cursor.Text(12), inMilliseconds: null);
                notifications.Add(new ChatNotification(id, title, state, threadId, turnId, unread?.Contains(threadId),
                    AwaitingAnswer: awaitingAnswer,
                    Model: DisplayText(cursor.Text(5).Trim(), 48),
                    ReasoningEffort: DisplayText(cursor.Text(6).Trim(), 16),
                    RecencyAt: recencyAt,
                    RawStatus: rawStatus,
                    WorkspaceName: workspaceName,
                    WorkspacePath: workspacePath,
                    GitBranch: gitBranch,
                    TokensUsed: tokensUsed,
                    IsPinned: isPinned,
                    TurnCompletedAt: turnCompletedAt));
            }

            rows = notifications.ToArray();
            return true;
        }
        catch (IOException)
        {
            // Continue searching N-1 candidates when an archive uses an incompatible schema or locked snapshot.
            return false;
        }
    }

    private static (string Sql, bool RecencyInMilliseconds) BuildSnapshotSql(
        HashSet<string> tCols,
        HashSet<string> uCols,
        bool hasQuestionProbe)
    {
        var titleExpr = (tCols.Contains("name"), tCols.Contains("title")) switch
        {
            (true, true) => "COALESCE(NULLIF(trim(t.name), ''), NULLIF(trim(t.title), ''))",
            (false, true) => "NULLIF(trim(t.title), '')",
            _ => "NULLIF(trim(t.name), '')",
        };

        var probeExpr = hasQuestionProbe ? ThreadItemsProbeSql : "0";
        var modelExpr = tCols.Contains("model") ? "COALESCE(t.model, '')" : "''";
        var effortExpr = tCols.Contains("reasoning_effort") ? "COALESCE(t.reasoning_effort, '')" : "''";
        var (recencyExpr, recencyMs) = tCols.Contains("recency_at_ms")
            ? ("COALESCE(CAST(t.recency_at_ms AS TEXT), '')", (bool?)true)
            : tCols.Contains("updated_at_ms")
                ? ("COALESCE(CAST(t.updated_at_ms AS TEXT), '')", (bool?)true)
                : tCols.Contains("updated_at")
                    ? ("COALESCE(CAST(t.updated_at AS TEXT), '')", (bool?)false)
                    : ("''", (bool?)true);
        var cwdExpr = tCols.Contains("cwd") ? "COALESCE(t.cwd, '')" : "''";
        var branchExpr = tCols.Contains("git_branch") ? "COALESCE(t.git_branch, '')" : "''";
        var tokensExpr = tCols.Contains("tokens_used") ? "COALESCE(CAST(t.tokens_used AS TEXT), '0')" : "'0'";
        var pinnedExpr = tCols.Contains("is_pinned") ? "COALESCE(CAST(t.is_pinned AS TEXT), '0')" : "'0'";
        var completedExpr = uCols.Contains("completed_at") ? "COALESCE(CAST(u.completed_at AS TEXT), '')" : "''";
        var latestOrderCol = uCols.Contains("rollout_ordinal") ? "rollout_ordinal" : "rowid";

        var where = new List<string>
        {
            $"{titleExpr} IS NOT NULL",
            "u.turn_id <> ''",
            "u.status IN ('inProgress', 'completed', 'failed', 'interrupted')",
        };
        if (tCols.Contains("archived"))
            where.Add("t.archived = 0");
        if (tCols.Contains("source"))
            where.Add("t.source = 'vscode'");
        if (tCols.Contains("originator"))
            where.Add("t.originator = 'Codex Desktop'");
        if (tCols.Contains("attached_thread_parent_id"))
            where.Add("t.attached_thread_parent_id IS NULL");

        var orderBy = tCols.Contains("recency_at_ms")
            ? "t.recency_at_ms DESC, t.id"
            : tCols.Contains("updated_at_ms")
                ? "t.updated_at_ms DESC, t.id"
                : tCols.Contains("updated_at")
                    ? "t.updated_at DESC, t.id"
                    : "t.id";

        var sql = $"""
            SELECT t.id, {titleExpr}, u.turn_id, u.status,
              {probeExpr},
              {modelExpr}, {effortExpr},
              {recencyExpr},
              {cwdExpr}, {branchExpr}, {tokensExpr}, {pinnedExpr}, {completedExpr}
            FROM threads AS t
            JOIN history.thread_turns AS u ON u.thread_id = t.id AND u.{latestOrderCol} = (
                SELECT max(latest.{latestOrderCol}) FROM history.thread_turns AS latest WHERE latest.thread_id = t.id
            )
            WHERE {string.Join(" AND ", where)}
            ORDER BY {orderBy}
            """;
        return (sql, recencyMs == true);
    }

    private static DateTimeOffset? ParseUnixTimestamp(string raw, bool? inMilliseconds)
    {
        if (string.IsNullOrWhiteSpace(raw) ||
            !long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ||
            value <= 0)
            return null;

        var isMs = inMilliseconds ?? value > 10_000_000_000L;
        try
        {
            return isMs
                ? DateTimeOffset.FromUnixTimeMilliseconds(value)
                : DateTimeOffset.FromUnixTimeSeconds(value);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    internal static (string Name, string FullPath) ExtractWorkspace(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return ("", "");

        var path = raw.Trim();
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            path = path[4..];
        path = path.TrimEnd('/', '\\');
        if (string.IsNullOrWhiteSpace(path))
            return ("", "");

        var name = Path.GetFileName(path);
        return (string.IsNullOrWhiteSpace(name) ? path : name, path);
    }

    internal static string ThreadUri(Guid id) => $"codex://threads/{id:D}";

    // Desktop's mark is per thread. Use it only when the local account and local host are unambiguous.
    private static HashSet<Guid>? DesktopUnread(string root)
    {
        var path = Path.Combine(root, ".codex-global-state.sqlite");
        if (!File.Exists(path)) return null;
        try
        {
            using var db = new ReadOnlySqlite(path);
            if (!db.HasTable("settings")) return null;
            var cols = db.GetColumns("settings");
            if (!cols.Contains("scope") || !cols.Contains("key") || !cols.Contains("value"))
                return null;

            using var query = db.Prepare(
                "SELECT value FROM settings WHERE scope='global' AND key LIKE 'electron-thread-read-state-v%' ORDER BY key DESC LIMIT 1");
            if (!query.MoveNext()) return null;

            using var json = JsonDocument.Parse(query.Text(0));
            var state = json.RootElement;
            if (!state.TryGetProperty("unreadByIdentity", out var identities) || identities.ValueKind != JsonValueKind.Object)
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
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            return null;
        }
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
