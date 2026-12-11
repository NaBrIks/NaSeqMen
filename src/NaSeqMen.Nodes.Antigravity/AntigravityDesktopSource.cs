// SPDX-License-Identifier: MIT
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NaSeqMen.Nodes.Codex;

namespace NaSeqMen.Nodes.Antigravity;

internal sealed record AntigravityConversation(string Id, Guid ConversationId, string Title, string State,
    DateTimeOffset Updated, DateTimeOffset? Viewed);

internal static partial class AntigravityDesktopSource
{
    private const string SnapshotSql = """
        SELECT conversation_id, title, status, not_fully_idle, killed, last_modified_time
        FROM conversation_summaries
        WHERE nesting_depth = 0 AND parent_conversation_id = '' AND step_count > 0
          AND length(trim(title)) > 0
        ORDER BY last_modified_time DESC, conversation_id
        """;

    internal static string AppData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".gemini", "antigravity");

    internal static AntigravityConversation[] Read(CancellationToken cancellationToken)
    {
        using var database = new ReadOnlySqlite(Path.Combine(AppData, "conversation_summaries.db"));
        using var cursor = database.Prepare(SnapshotSql);
        var rows = new List<AntigravityConversation>();
        while (cursor.MoveNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(cursor.Text(0), "D", out var id) ||
                !DateTimeOffset.TryParse(cursor.Text(5), CultureInfo.InvariantCulture, DateTimeStyles.None, out var updated))
                continue;

            var annotations = ReadAnnotations(id);
            if (ArchivedRegex().IsMatch(annotations)) continue;

            var viewed = ParseViewed(annotations);
            var state = Classify(cursor.Text(2), cursor.Text(3) == "1", cursor.Text(4) == "1", updated, viewed);
            var token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"antigravity/{id:D}")));
            rows.Add(new AntigravityConversation(token, id, cursor.Text(1).Trim(), state, updated, viewed));
        }
        return rows.ToArray();
    }

    private static string ReadAnnotations(Guid id)
    {
        var path = Path.Combine(AppData, "annotations", $"{id:D}.pbtxt");
        try
        {
            // The app writes protobuf text on one line. Quoted titles can contain field-like text.
            return QuotedFieldRegex().Replace(File.ReadAllText(path), "\"\"");
        }
        catch (FileNotFoundException)
        {
            return "";
        }
    }

    internal static DateTimeOffset? ReadViewed(Guid id) => ParseViewed(ReadAnnotations(id));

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

    private static string Classify(string status, bool background, bool killed, DateTimeOffset updated, DateTimeOffset? viewed) =>
        status switch
        {
            _ when killed => "attention",
            "CASCADE_RUN_STATUS_RUNNING" or "CASCADE_RUN_STATUS_BUSY" or "CASCADE_RUN_STATUS_CANCELING" => "working",
            "CASCADE_RUN_STATUS_IDLE" when background => "working",
            "CASCADE_RUN_STATUS_IDLE" => viewed >= updated ? "read" : "ready",
            _ => "attention",
        };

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
