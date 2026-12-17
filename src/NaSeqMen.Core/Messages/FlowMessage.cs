using System.Globalization;
using System.Text.Json;
using NaSeqMen.Core.Tags;

namespace NaSeqMen.Core.Messages;

/// <summary>
/// Event and data basket traveling along wires between node ports (Node-RED msg + unified TagFrame bus).
/// </summary>
public sealed class FlowMessage
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];

    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    public string? Topic { get; set; }

    public object? Payload { get; set; }

    public TagFrame? Frame { get; init; }

    public Dictionary<string, object?> Properties { get; init; } = new(StringComparer.Ordinal);

    public string? OriginNodeId { get; set; }

    public string? SourceNodeId { get; set; }

    public string? SourcePortId { get; set; }

    public int HopCount { get; set; }

    public static FlowMessage FromFrame(TagFrame frame, string? originNodeId = null)
    {
        object? payload;
        if (frame.Entries.Count == 1 && frame.Entries[0].Fields.Count == 1)
        {
            TagFieldValue single = default;
            foreach (var v in frame.Entries[0].Fields.Values) { single = v; break; }
            payload = single.Kind switch
            {
                TagValueKind.Number => single.NumberValue,
                TagValueKind.Bool => single.BoolValue,
                TagValueKind.Text => single.TextValue ?? string.Empty,
                TagValueKind.Trigger => single.TextValue ?? "trigger",
                _ => single.ToPlainObject(),
            };
        }
        else
        {
            payload = frame.ToDebugObject();
        }

        return new FlowMessage
        {
            Timestamp = frame.Timestamp,
            Topic = frame.Entries.Count == 1 ? frame.Entries[0].Tag : $"tags[{frame.Entries.Count}]",
            Payload = payload,
            Frame = frame,
            OriginNodeId = originNodeId,
        };
    }

    public TagFrame ResolveTagFrame()
    {
        if (Frame is not null)
            return Frame;

        var tag = string.IsNullOrWhiteSpace(Topic) ? "msg/default" : Topic.Trim();
        var val = FromRawObject(Payload);
        return TagFrame.Single(tag, StandardTagFields.Val, val, TagIntent.State, 0, SignalQuality.Good, Timestamp);
    }

    public FlowMessage Clone(object? newPayload = null, bool replacePayload = false)
    {
        TagFrame? nextFrame = Frame;
        object? nextPayload = Payload;
        if (replacePayload)
        {
            if (newPayload is TagFrame tf)
            {
                nextFrame = tf;
                nextPayload = tf.ToDebugObject();
            }
            else
            {
                nextPayload = newPayload;
                if (Frame is not null && Frame.Entries.Count == 1)
                {
                    var e = Frame.Entries[0];
                    var fields = new Dictionary<string, TagFieldValue>(1, StringComparer.Ordinal)
                    {
                        [StandardTagFields.Val] = FromRawObject(newPayload),
                    };
                    nextFrame = new TagFrame([new TagEntry { Tag = e.Tag, Seq = e.Seq, Intent = e.Intent, Quality = e.Quality, Fields = fields }], Timestamp);
                }
                else
                {
                    nextFrame = null;
                }
            }
        }

        return new FlowMessage
        {
            Id = Id,
            Timestamp = Timestamp,
            Topic = Topic,
            Payload = nextPayload,
            Frame = nextFrame,
            OriginNodeId = OriginNodeId,
            SourceNodeId = SourceNodeId,
            SourcePortId = SourcePortId,
            HopCount = HopCount,
            Properties = new Dictionary<string, object?>(Properties, StringComparer.Ordinal),
        };
    }

    public FlowMessage WithPayload(object? payload) => Clone(payload, replacePayload: true);

    public string PayloadAsString()
    {
        return Payload switch
        {
            null => string.Empty,
            string s => s,
            JsonElement je => je.ValueKind == JsonValueKind.String ? je.GetString() ?? string.Empty : je.GetRawText(),
            _ => Payload.ToString() ?? string.Empty,
        };
    }

    private static TagFieldValue FromRawObject(object? raw) => raw switch
    {
        null => TagFieldValue.Trigger(),
        TagFieldValue tfv => tfv,
        bool b => TagFieldValue.FromBool(b),
        int i => TagFieldValue.FromNumber(i),
        long l => TagFieldValue.FromNumber(l),
        float f => TagFieldValue.FromNumber(f),
        double d => TagFieldValue.FromNumber(d),
        decimal m => TagFieldValue.FromNumber((double)m),
        byte[] bytes => TagFieldValue.FromBytes(bytes),
        float[] vec => TagFieldValue.FromVector(vec),
        AudioMeterReading meter => TagFieldValue.FromMeter(meter),
        JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd) => TagFieldValue.FromNumber(jd),
        JsonElement je when je.ValueKind == JsonValueKind.True => TagFieldValue.FromBool(true),
        JsonElement je when je.ValueKind == JsonValueKind.False => TagFieldValue.FromBool(false),
        JsonElement je when je.ValueKind == JsonValueKind.String => TagFieldValue.FromText(je.GetString()),
        string s when bool.TryParse(s.Trim(), out var sb) => TagFieldValue.FromBool(sb),
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var sd) => TagFieldValue.FromNumber(sd),
        string s => TagFieldValue.FromText(s),
        _ => TagFieldValue.FromText(raw.ToString()),
    };
}
