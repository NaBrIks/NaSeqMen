using System.Globalization;
using System.Text.Json;

namespace NaSeqMen.Core.Tags;

/// <summary>MQTT-compatible hierarchical tag path builder, wildcard matcher, and 1:1 topic mapper.</summary>
public static class MqttTagPath
{
    public static string SanitizeSegment(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "_";

        var src = raw.Trim();
        return string.Create(src.Length, src, static (dest, s) =>
        {
            for (var i = 0; i < s.Length; i++)
            {
                var ch = s[i];
                dest[i] = ch is '/' or '+' or '#' or '\0' ? '_' : ch;
            }
        });
    }

    public static string BuildTag(string prefix, string rawEntity)
    {
        var cleanPrefix = string.IsNullOrWhiteSpace(prefix) ? "src" : prefix.Trim().Trim('/');
        return $"{cleanPrefix}/{SanitizeSegment(rawEntity)}";
    }

    /// <summary>Matches MQTT wildcards (+ for single level, # for remaining levels) case-insensitively. Empty filter matches any topic.</summary>
    public static bool MatchesFilter(string? filter, string? topic)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return true;
        if (string.IsNullOrEmpty(topic))
            return false;

        var f = filter.Trim();
        if (string.Equals(f, topic, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!f.Contains('+') && !f.Contains('#'))
        {
            // Also support convenient bare leaf match when filter has no slash (e.g. "Mic_Aux" or "Mic 2" matches "obs1/Mic_Aux")
            if (!f.Contains('/') && topic.Contains('/'))
            {
                var leaf = topic[(topic.LastIndexOf('/') + 1)..];
                if (string.Equals(leaf, SanitizeSegment(f), StringComparison.OrdinalIgnoreCase)
                    || leaf.Contains(f, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return topic.Contains(f, StringComparison.OrdinalIgnoreCase);
        }

        var fSegs = f.Split('/');
        var tSegs = topic.Split('/');

        for (var i = 0; i < fSegs.Length; i++)
        {
            var seg = fSegs[i];
            if (seg == "#")
                return true;
            if (i >= tSegs.Length)
                return false;
            if (seg != "+" && !string.Equals(seg, tSegs[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return fSegs.Length == tSegs.Length;
    }

    public static IReadOnlyList<(string Topic, string Payload)> ToMqttTopics(TagEntry entry)
    {
        var list = new List<(string, string)>(entry.Fields.Count);
        var suffix = entry.Intent == TagIntent.Command ? "/set" : string.Empty;
        foreach (var (field, value) in entry.Fields)
        {
            var topic = $"{entry.Tag}/{field}{suffix}";
            var payload = FormatFieldPayload(value);
            list.Add((topic, payload));
        }
        return list;
    }

    public static TagEntry FromMqttTopic(string topic, string payload)
    {
        var trimmed = topic.Trim().Trim('/');
        var intent = TagIntent.State;
        if (trimmed.EndsWith("/set", StringComparison.OrdinalIgnoreCase))
        {
            intent = TagIntent.Command;
            trimmed = trimmed[..^4];
        }

        var slash = trimmed.LastIndexOf('/');
        var tag = slash > 0 ? trimmed[..slash] : trimmed;
        var fieldName = slash > 0 ? trimmed[(slash + 1)..] : StandardTagFields.Val;
        var fieldVal = ParseFieldPayload(payload);

        return new TagEntry
        {
            Tag = tag,
            Intent = intent,
            Fields = new Dictionary<string, TagFieldValue>(1, StringComparer.Ordinal)
            {
                [fieldName] = fieldVal,
            },
        };
    }

    private static string FormatFieldPayload(TagFieldValue v) => v.Kind switch
    {
        TagValueKind.Bool => v.BoolValue ? "true" : "false",
        TagValueKind.Number => v.NumberValue.ToString("0.####", CultureInfo.InvariantCulture),
        TagValueKind.Trigger => v.TextValue ?? "trigger",
        TagValueKind.Text => v.TextValue ?? string.Empty,
        TagValueKind.Bytes => Convert.ToBase64String(v.BytesValue ?? Array.Empty<byte>()),
        _ => JsonSerializer.Serialize(v.ToPlainObject()),
    };

    private static TagFieldValue ParseFieldPayload(string raw)
    {
        var s = (raw ?? string.Empty).Trim();
        if (bool.TryParse(s, out var b))
            return TagFieldValue.FromBool(b);
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
            return TagFieldValue.FromNumber(num);
        return TagFieldValue.FromText(s);
    }
}
