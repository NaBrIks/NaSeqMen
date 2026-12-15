// SPDX-License-Identifier: MIT
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NaSeqMen.Nodes.Codex;
using NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Nodes.Antigravity;

internal sealed record AntigravityConversation(string Id, Guid ConversationId, string Title, string State,
    DateTimeOffset Updated, DateTimeOffset? Viewed);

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
                var state = Classify(cursor.Text(2), cursor.Text(3) == "1", cursor.Text(4) == "1", updated, viewed);
                var token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"antigravity/{id:D}")));
                list.Add(new AntigravityConversation(token, id, cursor.Text(1).Trim(), state, updated, viewed));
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

        var where = new List<string> { "length(trim(title)) > 0" };
        if (cols.Contains("nesting_depth"))
            where.Add("nesting_depth = 0");
        if (cols.Contains("parent_conversation_id"))
            where.Add("parent_conversation_id = ''");
        if (cols.Contains("step_count"))
            where.Add("step_count > 0");

        return $"""
            SELECT conversation_id, title, {statusCol}, {notIdleExpr}, {killedExpr}, {timeCol}
            FROM conversation_summaries
            WHERE {string.Join(" AND ", where)}
            ORDER BY {timeCol} DESC, conversation_id
            """;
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

    private static string Classify(string status, bool background, bool killed, DateTimeOffset updated, DateTimeOffset? viewed)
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
                return background ? "working" : (viewed >= updated ? "read" : "ready");
        }

        if (status.Contains("RUNNING", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("BUSY", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("CANCEL", StringComparison.OrdinalIgnoreCase))
            return "working";

        if (status.Contains("IDLE", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("COMPLETE", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("DONE", StringComparison.OrdinalIgnoreCase))
            return viewed >= updated ? "read" : "ready";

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

    [GeneratedRegex(@"(?:^|[\s}])last_user_view_time\s*:\s*\{\s*seconds\s*:\s*(?<seconds>[0-9]+)(?:\s+nanos\s*:\s*(?<nanos>[0-9]+))?\s*\}")]
    private static partial Regex ViewedRegex();

    [GeneratedRegex(@"""(?:\\.|[^""\\])*""", RegexOptions.NonBacktracking)]
    private static partial Regex QuotedFieldRegex();
}
