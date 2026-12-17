using System.Text.Json.Serialization;

namespace NaSeqMen.Core.Tags;

/// <summary>A single logical entity snapshot/command inside a TagFrame.</summary>
public sealed class TagEntry
{
    public required string Tag { get; init; }
    public uint Seq { get; init; }
    public TagIntent Intent { get; init; } = TagIntent.State;
    public SignalQuality Quality { get; init; } = SignalQuality.Good;
    public required IReadOnlyDictionary<string, TagFieldValue> Fields { get; init; }

    public bool TryGetField(string fieldName, out TagFieldValue value)
        => Fields.TryGetValue(fieldName, out value);

    public TagFieldValue? PrimaryValue
    {
        get
        {
            if (Fields.Count == 0) return null;
            if (Fields.TryGetValue(StandardTagFields.Val, out var val)) return val;
            if (Fields.TryGetValue(StandardTagFields.Meter, out var meter)) return meter;
            if (Fields.TryGetValue(StandardTagFields.Vol, out var vol)) return vol;
            if (Fields.TryGetValue(StandardTagFields.Mute, out var mute)) return mute;
            foreach (var kv in Fields) return kv.Value;
            return null;
        }
    }

    public object ToDebugObject()
    {
        var fields = new Dictionary<string, object?>(Fields.Count, StringComparer.Ordinal);
        foreach (var (k, v) in Fields)
            fields[k] = v.ToPlainObject();
        return new
        {
            tag = Tag,
            seq = Seq,
            intent = Intent == TagIntent.Command ? "command" : "state",
            quality = Quality.ToString().ToLowerInvariant(),
            fields,
        };
    }
}

/// <summary>Unified frame carrying 1..N tag entries without single-vs-batch format splits.</summary>
public sealed class TagFrame
{
    public IReadOnlyList<TagEntry> Entries { get; }
    public DateTimeOffset Timestamp { get; }

    public TagFrame(IReadOnlyList<TagEntry> entries, DateTimeOffset? timestamp = null)
    {
        Entries = entries ?? throw new ArgumentNullException(nameof(entries));
        Timestamp = timestamp ?? DateTimeOffset.UtcNow;
    }

    public TagEntry? First => Entries.Count > 0 ? Entries[0] : null;

    public static TagFrame Single(
        string tag,
        string fieldName,
        TagFieldValue value,
        TagIntent intent = TagIntent.State,
        uint seq = 0,
        SignalQuality quality = SignalQuality.Good,
        DateTimeOffset? timestamp = null)
    {
        var fields = new Dictionary<string, TagFieldValue>(1, StringComparer.Ordinal)
        {
            [fieldName] = value,
        };
        return new TagFrame([new TagEntry { Tag = tag, Seq = seq, Intent = intent, Quality = quality, Fields = fields }], timestamp);
    }

    public bool TryFind(string pattern, out TagEntry entry)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            if (Entries.Count > 0)
            {
                entry = Entries[0];
                return true;
            }
            entry = null!;
            return false;
        }

        foreach (var candidate in Entries)
        {
            if (MqttTagPath.MatchesFilter(pattern, candidate.Tag))
            {
                entry = candidate;
                return true;
            }
        }

        entry = null!;
        return false;
    }

    public TagFrame Filter(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return Entries.Count <= 1 ? this : new TagFrame([Entries[0]], Timestamp);

        var matched = new List<TagEntry>();
        foreach (var entry in Entries)
        {
            if (MqttTagPath.MatchesFilter(pattern, entry.Tag))
                matched.Add(entry);
        }
        return new TagFrame(matched, Timestamp);
    }

    public object ToDebugObject()
    {
        if (Entries.Count == 1)
            return Entries[0].ToDebugObject();

        return new
        {
            count = Entries.Count,
            entries = Entries.Select(e => e.ToDebugObject()).ToArray(),
        };
    }
}

[Flags]
public enum TagAccess
{
    Read = 1,
    Write = 2,
    ReadWrite = Read | Write,
}

/// <summary>Metadata passport for one field of a TagDescriptor (published out-of-band).</summary>
public sealed record TagFieldDescriptor(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] TagValueKind Kind,
    [property: JsonPropertyName("access")] TagAccess Access,
    [property: JsonPropertyName("unit")] SignalUnit Unit = SignalUnit.None,
    [property: JsonPropertyName("min")] double? Min = null,
    [property: JsonPropertyName("max")] double? Max = null,
    [property: JsonPropertyName("options")] string[]? Options = null);

/// <summary>Metadata passport for an addressable entity published by a source/bridge node.</summary>
public sealed record TagDescriptor(
    [property: JsonPropertyName("tag")] string Tag,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("fields")] IReadOnlyList<TagFieldDescriptor> Fields,
    [property: JsonPropertyName("group")] string? Group = null);
