// SPDX-License-Identifier: MIT
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NaSeqMen.Nodes.Codex;
using NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Nodes.Antigravity;

internal sealed record AntigravityConversation(
    string Id,
    Guid ConversationId,
    string Title,
    string State,
    DateTimeOffset Updated,
    DateTimeOffset? Viewed,
    string RawStatus = "",
    bool NotFullyIdle = false,
    bool Killed = false,
    int StepCount = 0,
    string WorkspaceName = "",
    string WorkspacePath = "",
    DateTimeOffset? LastUserInput = null,
    bool IsPinned = false,
    bool PlanExecute = false);

internal static partial class AntigravityDesktopSource
{
    internal static string DefaultDataDirectory()
    {
        string? unused = null;
        return DesktopProcessProbe.ResolveDataDirectory(
            null,
            null,
            ref unused,
            "ANTIGRAVITY_APP_DATA_DIR",
            ".gemini",
            "antigravity");
    }

    internal static AntigravityConversation[] Read(CancellationToken cancellationToken)
        => Read(DefaultDataDirectory(), cancellationToken);

    internal static AntigravityConversation[] Read(string? dataDirectory, CancellationToken cancellationToken)
    {
        var root = string.IsNullOrWhiteSpace(dataDirectory) ? DefaultDataDirectory() : dataDirectory.Trim();
        if (!Path.IsPathFullyQualified(root))
            throw new IOException("Antigravity data directory must be an absolute path.");
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Antigravity data directory not found: '{root}'.");

        var dbFiles = ReadOnlySqlite.FindVersionedFiles(
            root,
            "conversation_summaries_",
            ".db",
            "conversation_summaries.db");

        if (dbFiles.Count == 0)
            throw new FileNotFoundException($"Antigravity database not found in '{root}'.");

        foreach (var dbPath in dbFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryReadDatabase(root, dbPath, cancellationToken, out var rows))
                return rows;
        }

        throw new SqliteSchemaException(
            "antigravity.schema_unsupported",
            $"No compatible conversation_summaries SQLite schema found in '{root}'.");
    }

    private static bool TryReadDatabase(
        string root,
        string dbPath,
        CancellationToken cancellationToken,
        out AntigravityConversation[] rows)
    {
        rows = [];
        try
        {
            using var database = new ReadOnlySqlite(dbPath);
            if (!database.HasTable("conversation_summaries"))
                return false;

            var cols = database.GetColumns("conversation_summaries");
            var statusCol = cols.Contains("status") ? "status" : cols.Contains("state") ? "state" : null;
            var timeCol = cols.Contains("last_modified_time") ? "last_modified_time"
                : cols.Contains("updated_at") ? "updated_at" : null;

            if (!cols.Contains("conversation_id") || !cols.Contains("title") || statusCol is null || timeCol is null)
                return false;

            var sql = BuildSnapshotSql(cols, statusCol, timeCol);
            using var cursor = database.Prepare(sql);
            var list = new List<AntigravityConversation>();
            while (cursor.MoveNext())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Guid.TryParseExact(cursor.Text(0), "D", out var id) ||
                    !DateTimeOffset.TryParse(cursor.Text(5), CultureInfo.InvariantCulture, DateTimeStyles.None, out var updated))
                    continue;

                var annotations = ReadAnnotations(root, id);
                if (ArchivedRegex().IsMatch(annotations)) continue;

                var viewed = ParseViewed(annotations);
                var rawStatus = cursor.Text(2);
                var notFullyIdle = cursor.Text(3) == "1";
                var killed = cursor.Text(4) == "1";
                var stepCount = int.TryParse(cursor.Text(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out var steps)
                    ? steps
                    : 0;
                var (workspaceName, workspacePath) = ExtractWorkspace(cursor.Text(7));
                var lastUserInput = DateTimeOffset.TryParse(cursor.Text(8), CultureInfo.InvariantCulture, DateTimeStyles.None, out var lui)
                    ? lui
                    : (DateTimeOffset?)null;
                var isPinned = PinnedRegex().IsMatch(annotations);
                var planExecute = PlanExecuteRegex().IsMatch(annotations);

                var state = Classify(rawStatus, notFullyIdle, killed, updated, viewed);
                var token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"antigravity/{id:D}")));
                list.Add(new AntigravityConversation(
                    token,
                    id,
                    cursor.Text(1).Trim(),
                    state,
                    updated,
                    viewed,
                    rawStatus,
                    notFullyIdle,
                    killed,
                    stepCount,
                    workspaceName,
                    workspacePath,
                    lastUserInput,
                    isPinned,
                    planExecute));
            }

            rows = list.ToArray();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static string BuildSnapshotSql(HashSet<string> cols, string statusCol, string timeCol)
    {
        var notIdleExpr = cols.Contains("not_fully_idle") ? "not_fully_idle" : "'0'";
        var killedExpr = cols.Contains("killed") ? "killed" : "'0'";
        var stepCountExpr = cols.Contains("step_count") ? "COALESCE(CAST(step_count AS TEXT), '0')" : "'0'";
        var workspaceExpr = cols.Contains("workspace_uris") ? "COALESCE(workspace_uris, '')" : "''";
        var userInputExpr = cols.Contains("last_user_input_time") ? "COALESCE(CAST(last_user_input_time AS TEXT), '')" : "''";

        var where = new List<string> { "length(trim(title)) > 0" };
        if (cols.Contains("nesting_depth"))
            where.Add("nesting_depth = 0");
        if (cols.Contains("parent_conversation_id"))
            where.Add("parent_conversation_id = ''");
        if (cols.Contains("step_count"))
            where.Add("step_count > 0");

        return $"""
            SELECT conversation_id, title, {statusCol}, {notIdleExpr}, {killedExpr}, {timeCol},
                   {stepCountExpr}, {workspaceExpr}, {userInputExpr}
            FROM conversation_summaries
            WHERE {string.Join(" AND ", where)}
            ORDER BY {timeCol} DESC, conversation_id
            """;
    }

    internal static (string Name, string FullPath) ExtractWorkspace(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return ("", "");

        string? firstUri = null;
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var elem in doc.RootElement.EnumerateArray())
                    {
                        if (elem.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(elem.GetString()))
                        {
                            firstUri = elem.GetString();
                            break;
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed JSON workspace array.
            }
        }
        else
        {
            firstUri = trimmed;
        }

        if (string.IsNullOrWhiteSpace(firstUri))
            return ("", "");

        var path = firstUri;
        if (Uri.TryCreate(firstUri, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            path = uri.LocalPath;
        }
        else
        {
            path = Uri.UnescapeDataString(firstUri);
            if (path.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
                path = path["file:///".Length..];
        }

        path = path.Trim().TrimEnd('/', '\\');
        if (string.IsNullOrWhiteSpace(path))
            return ("", "");

        var folder = Path.GetFileName(path);
        return (string.IsNullOrWhiteSpace(folder) ? path : folder, path);
    }

    private static string ReadAnnotations(string root, Guid id)
    {
        var path = Path.Combine(root, "annotations", $"{id:D}.pbtxt");
        try
        {
            // The app writes protobuf text on one line. Quoted titles can contain field-like text.
            return QuotedFieldRegex().Replace(File.ReadAllText(path), "\"\"");
        }
        catch (IOException)
        {
            return "";
        }
    }

    internal static DateTimeOffset? ReadViewed(Guid id) => ReadViewed(DefaultDataDirectory(), id);

    internal static DateTimeOffset? ReadViewed(string dataDirectory, Guid id)
        => ParseViewed(ReadAnnotations(dataDirectory, id));

    private static DateTimeOffset? ParseViewed(string annotations)
    {
        var match = ViewedRegex().Match(annotations);
        if (!match.Success || !long.TryParse(match.Groups["seconds"].Value, CultureInfo.InvariantCulture, out var seconds)
            || seconds < 0 || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            return null;

        var time = DateTimeOffset.FromUnixTimeSeconds(seconds);
        if (int.TryParse(match.Groups["nanos"].Value, CultureInfo.InvariantCulture, out var nanos) && nanos is >= 0 and < 1_000_000_000)
            time = time.AddTicks(nanos / 100);
        return time;
    }

    internal static string Classify(string status, bool background, bool killed, DateTimeOffset updated, DateTimeOffset? viewed)
    {
        if (killed)
            return "attention";

        switch (status)
        {
            case "CASCADE_RUN_STATUS_RUNNING":
            case "CASCADE_RUN_STATUS_BUSY":
            case "CASCADE_RUN_STATUS_CANCELING":
                return "working";
            case "CASCADE_RUN_STATUS_IDLE":
                // Note: not_fully_idle stays 1 while background daemons/subagents are running even after the turn is IDLE.
                return viewed >= updated ? "read" : "ready";
        }

        if (status.Contains("RUNNING", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("BUSY", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("CANCEL", StringComparison.OrdinalIgnoreCase))
            return "working";

        if (status.Contains("IDLE", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("COMPLETE", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("DONE", StringComparison.OrdinalIgnoreCase))
            return viewed >= updated ? "read" : "ready";

        _ = background;
        return "attention";
    }

    internal static string DisplayTitle(string title)
    {
        var output = new StringBuilder(Math.Min(96, title.Length));
        var bytes = 0;
        foreach (var rune in title.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > 96) break;
            output.Append(Rune.IsControl(rune) ? " " : rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }
        return output.ToString();
    }

    [GeneratedRegex(@"(?:^|[\s}])archived\s*:\s*true\b")]
    private static partial Regex ArchivedRegex();

    [GeneratedRegex(@"(?:^|[\s}])pinned\s*:\s*true\b")]
    private static partial Regex PinnedRegex();

    [GeneratedRegex(@"(?:^|[\s}])plan_execute\s*:\s*true\b")]
    private static partial Regex PlanExecuteRegex();

    [GeneratedRegex(@"(?:^|[\s}])last_user_view_time\s*:\s*\{\s*seconds\s*:\s*(?<seconds>[0-9]+)(?:\s+nanos\s*:\s*(?<nanos>[0-9]+))?\s*\}")]
    private static partial Regex ViewedRegex();

    [GeneratedRegex(@"""(?:\\.|[^""\\])*""", RegexOptions.NonBacktracking)]
    private static partial Regex QuotedFieldRegex();
}
