using System.Formats.Cbor;
using System.Text;
using System.Text.Json;

namespace NaSeqMen.Nodes.NaFlexDeck;

internal record PanelState(int Request, bool Ok, string Error, string Device, string Profile, int Revision,
    int Generation, string[] Profiles, string[] Channels, string Theme);
internal record PanelStateUpdate(PanelState State, bool ProfileChanged, bool ReportTheme);
internal record PanelEvent(string Profile, int Generation, string Channel, string Value);
internal record Notification(string Id, string Title, string State, string Source, string Model, string ReasoningEffort,
    string Context = "", string Detail = "");
internal readonly record struct NotificationChunk(IReadOnlyList<Notification> Rows, int Offset)
{
    public int Count => Math.Min(10, Rows.Count - Offset);
}

internal static class PanelProtocol
{
    internal const int Read = 12, Select = 13, Write = 14, SetTheme = 17;
    private const int SupportedRevision = 2;

    internal static bool IsTheme(string? theme) => theme is "light" or "cream" or "emerald" or "dark";

    internal static byte[] Command(int op, int request, PanelState? current = null, string? target = null,
        NotificationChunk? chunk = null)
    {
        var w = new CborWriter();
        w.WriteStartArray(3);
        w.WriteInt32(1); w.WriteInt32(op);
        w.WriteStartMap(op switch
        {
            Read => 1, Select => 3, Write => 7, SetTheme => 2, _ => throw new ArgumentOutOfRangeException(nameof(op))
        });
        w.WriteTextString("request"); w.WriteInt32(request);
        if (op == SetTheme)
        {
            if (!IsTheme(target)) throw new InvalidDataException("naflexdeck.unknownTheme");
            w.WriteTextString("theme"); w.WriteTextString(target!);
        }
        if (op is Select or Write)
        {
            w.WriteTextString("profile"); w.WriteTextString(op == Select ? target! : current!.Profile);
            w.WriteTextString("generation"); w.WriteInt32(current!.Generation);
        }
        if (op == Write)
        {
            var part = chunk ?? throw new ArgumentNullException(nameof(chunk));
            var supportsDetails = current!.Channels.Contains("details", StringComparer.Ordinal);
            var supportsCustomSources = current!.Channels.Contains("custom_sources", StringComparer.Ordinal);
            w.WriteTextString("channel"); w.WriteTextString("notifications");
            w.WriteTextString("offset"); w.WriteInt32(part.Offset);
            w.WriteTextString("total"); w.WriteInt32(part.Rows.Count);
            w.WriteTextString("value"); w.WriteStartArray(part.Count);
            for (int i = 0; i < part.Count; i++)
            {
                var row = part.Rows[part.Offset + i];
                var wireSource = supportsCustomSources || row.Source is ("codex" or "antigravity" or "claude")
                    ? row.Source
                    : "claude";
                if (supportsDetails)
                {
                    w.WriteStartMap(8);
                    w.WriteTextString("id"); w.WriteTextString(row.Id);
                    w.WriteTextString("title"); w.WriteTextString(row.Title);
                    w.WriteTextString("state"); w.WriteTextString(row.State);
                    w.WriteTextString("source"); w.WriteTextString(wireSource);
                    w.WriteTextString("model"); w.WriteTextString(row.Model);
                    w.WriteTextString("reasoningEffort"); w.WriteTextString(row.ReasoningEffort);
                    w.WriteTextString("context"); w.WriteTextString(row.Context);
                    w.WriteTextString("detail"); w.WriteTextString(row.Detail);
                    w.WriteEndMap();
                }
                else
                {
                    var legacyModel = string.IsNullOrEmpty(row.Model) && !string.IsNullOrEmpty(row.Context)
                        ? ClampUtf8(row.Context, 48)
                        : row.Model;
                    w.WriteStartMap(6);
                    w.WriteTextString("id"); w.WriteTextString(row.Id);
                    w.WriteTextString("title"); w.WriteTextString(row.Title);
                    w.WriteTextString("state"); w.WriteTextString(row.State);
                    w.WriteTextString("source"); w.WriteTextString(wireSource);
                    w.WriteTextString("model"); w.WriteTextString(legacyModel);
                    w.WriteTextString("reasoningEffort"); w.WriteTextString(row.ReasoningEffort);
                    w.WriteEndMap();
                }
            }
            w.WriteEndArray();
        }
        w.WriteEndMap();
        w.WriteEndArray();
        return w.Encode();
    }

    internal static byte[] WriteSourcesCommand(int request, PanelState current, IReadOnlyList<string> onlineSources)
    {
        var w = new CborWriter();
        w.WriteStartArray(3);
        w.WriteInt32(1); w.WriteInt32(Write);
        w.WriteStartMap(5);
        w.WriteTextString("request"); w.WriteInt32(request);
        w.WriteTextString("profile"); w.WriteTextString(current.Profile);
        w.WriteTextString("generation"); w.WriteInt32(current.Generation);
        w.WriteTextString("channel"); w.WriteTextString("sources");
        w.WriteTextString("value"); w.WriteStartArray(onlineSources.Count);
        foreach (var src in onlineSources)
            w.WriteTextString(src);
        w.WriteEndArray();
        w.WriteEndMap();
        w.WriteEndArray();
        return w.Encode();
    }

    internal static string[] ParseSources(object? raw, bool supportsCustomSources = false)
    {
        if (raw is null) return [];

        IEnumerable<string?> candidates;
        if (raw is string[] arr)
        {
            candidates = arr;
        }
        else if (raw is IEnumerable<string> seq)
        {
            candidates = seq;
        }
        else
        {
            var json = raw is JsonElement elem ? elem : JsonSerializer.SerializeToElement(raw);
            if (json.ValueKind == JsonValueKind.Object &&
                json.TryGetProperty("online", out var onlineProp))
            {
                json = onlineProp;
            }
            if (json.ValueKind != JsonValueKind.Array)
                return [];
            candidates = json.EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString());
        }

        return candidates
            .Where(s => !string.IsNullOrWhiteSpace(s) && Encoding.UTF8.GetByteCount(s) <= 16 &&
                        !s.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            .Select(s => supportsCustomSources || s is ("codex" or "antigravity" or "claude") ? s! : "claude")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
    }

    internal static IReadOnlyList<Notification> Rows(object? payload)
    {
        var data = payload is JsonElement json ? json : JsonSerializer.SerializeToElement(payload);
        if (data.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("naflexdeck.invalidCollection");
        var rows = new List<Notification>(data.GetArrayLength());
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in data.EnumerateArray())
        {
            static string Field(JsonElement item, string name, int maxBytes = 96, bool allowEmpty = false)
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value) ||
                    value.ValueKind != JsonValueKind.String || value.GetString() is not { } text ||
                    (!allowEmpty && text.Length == 0) || Encoding.UTF8.GetByteCount(text) > maxBytes ||
                    text.Any(char.IsControl))
                    throw new InvalidDataException("naflexdeck.invalidCollection");
                return text;
            }
            static string OptionalField(JsonElement item, string name, int maxBytes)
            {
                if (!item.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                    return "";
                if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text ||
                    Encoding.UTF8.GetByteCount(text) > maxBytes || text.Any(char.IsControl))
                    throw new InvalidDataException("naflexdeck.invalidCollection");
                return text;
            }
            var row = new Notification(
                Field(item, "id"),
                Field(item, "title"),
                Field(item, "state"),
                Field(item, "source", 16),
                Field(item, "model", 48, allowEmpty: true),
                Field(item, "reasoningEffort", 16, allowEmpty: true),
                OptionalField(item, "context", 64),
                OptionalField(item, "detail", 32));
            if (!ids.Add(row.Id) || row.State is not ("working" or "ready" or "attention" or "read"))
                throw new InvalidDataException("naflexdeck.invalidCollection");
            rows.Add(row);
        }
        return rows;
    }

    internal static object Decode(ReadOnlyMemory<byte> bytes)
    {
        var r = new CborReader(bytes, CborConformanceMode.Strict);
        if (r.ReadStartArray() != 3 || r.ReadInt32() != 1) throw Invalid();
        int op = r.ReadInt32();
        object message = op switch
        {
            0 when r.ReadTextString() is "NaFlexDeck" or "NaSDeck" => "hello",
            15 => State(r),
            16 => Event(r),
            5 => throw new InvalidDataException(r.ReadTextString()),
            _ => throw Invalid()
        };
        r.ReadEndArray();
        if (r.BytesRemaining != 0) throw Invalid();
        return message;
    }

    private static PanelState State(CborReader r)
    {
        if (r.ReadStartMap() != 10) throw Invalid();
        int request = -1, generation = -1, revision = -1;
        bool? ok = null;
        string? error = null, device = null, profile = null, theme = null;
        string[]? profiles = null, channels = null;
        for (int i = 0; i < 10; i++)
        {
            switch (r.ReadTextString())
            {
                case "request": request = r.ReadInt32(); break;
                case "ok": ok = r.ReadBoolean(); break;
                case "error": error = r.ReadTextString(); break;
                case "device": device = r.ReadTextString(); break;
                case "profile": profile = r.ReadTextString(); break;
                case "revision": revision = r.ReadInt32(); break;
                case "generation": generation = r.ReadInt32(); break;
                case "profiles": profiles = Strings(r); break;
                case "channels": channels = Strings(r); break;
                case "theme": theme = r.ReadTextString(); break;
                default: throw Invalid();
            }
        }
        r.ReadEndMap();
        if (request < 0 || generation < 1 || revision < 1 || ok is null || error is null ||
            string.IsNullOrEmpty(device) || string.IsNullOrEmpty(profile) || profiles is null ||
            !profiles.Contains(profile) || !IsTheme(theme) || channels is null ||
            !new[] { "open", "notifications", "trigger" }.All(channels.Contains))
            throw Invalid();
        if (revision != SupportedRevision)
            throw new InvalidDataException("naflexdeck.unsupportedRevision");
        return new PanelState(request, ok.Value, error, device, profile, revision, generation, profiles, channels, theme!);
    }

    private static PanelEvent Event(CborReader r)
    {
        if (r.ReadStartMap() != 4) throw Invalid();
        string? profile = null, channel = null, value = null;
        int generation = -1;
        for (int i = 0; i < 4; i++)
        {
            switch (r.ReadTextString())
            {
                case "profile": profile = r.ReadTextString(); break;
                case "generation": generation = r.ReadInt32(); break;
                case "channel": channel = r.ReadTextString(); break;
                case "value": value = r.ReadTextString(); break;
                default: throw Invalid();
            }
        }
        r.ReadEndMap();
        if (string.IsNullOrEmpty(profile) || generation < 1 || channel is not ("open" or "trigger") ||
            string.IsNullOrEmpty(value) || Encoding.UTF8.GetByteCount(value) > 96) throw Invalid();
        return new PanelEvent(profile, generation, channel, value);
    }

    private static string[] Strings(CborReader r)
    {
        int count = r.ReadStartArray() ?? -1;
        if (count is < 0 or > 64) throw Invalid();
        var items = new string[count];
        for (int i = 0; i < count; i++) items[i] = r.ReadTextString();
        r.ReadEndArray();
        if (!items.Distinct(StringComparer.Ordinal).Count().Equals(count)) throw Invalid();
        return items;
    }

    private static string ClampUtf8(string input, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(input) <= maxBytes) return input;
        var sb = new StringBuilder(Math.Min(input.Length, maxBytes));
        var bytes = 0;
        foreach (var rune in input.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > maxBytes) break;
            sb.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }
        return sb.ToString();
    }

    private static InvalidDataException Invalid() => new("naflexdeck.invalidWire");
}
