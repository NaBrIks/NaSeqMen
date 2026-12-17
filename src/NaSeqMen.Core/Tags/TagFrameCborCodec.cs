using System.Collections.Concurrent;
using System.Formats.Cbor;

namespace NaSeqMen.Core.Tags;

/// <summary>Bi-directional compact uint16 alias table mapping hierarchical tags onto CBOR wire IDs.</summary>
public sealed class TagAliasTable
{
    private readonly ConcurrentDictionary<string, ushort> _tagToId = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<ushort, string> _idToTag = new();
    private int _nextId;

    public ushort Register(string tag)
    {
        if (_tagToId.TryGetValue(tag, out var existing))
            return existing;

        var id = checked((ushort)Interlocked.Increment(ref _nextId));
        if (_tagToId.TryAdd(tag, id))
        {
            _idToTag[id] = tag;
            return id;
        }
        return _tagToId[tag];
    }

    public void Bind(ushort id, string tag)
    {
        _tagToId[tag] = id;
        _idToTag[id] = tag;
    }

    public bool TryGetId(string tag, out ushort id) => _tagToId.TryGetValue(tag, out id);
    public bool TryGetTag(ushort id, out string tag) => _idToTag.TryGetValue(id, out tag!);
}

/// <summary>
/// NaTagStream v1 hybrid CBOR codec (RFC 8949):
/// [1, timestampUnixMs, [ entryMap... ]]
/// Standard header &amp; hot fields use 1-byte unsigned integer keys; custom/user fields use UTF-8 text keys in the same map.
/// </summary>
public static class TagFrameCborCodec
{
    public const int ProtocolVersion = 1;
    private const int KeyTag = 1;
    private const int KeySeq = 2;
    private const int KeyFlags = 3;

    public static byte[] Encode(TagFrame frame, TagAliasTable? aliases = null)
    {
        var w = new CborWriter();
        w.WriteStartArray(3);
        w.WriteInt32(ProtocolVersion);
        w.WriteInt64(frame.Timestamp.ToUnixTimeMilliseconds());
        w.WriteStartArray(frame.Entries.Count);

        foreach (var entry in frame.Entries)
        {
            w.WriteStartMap(3 + entry.Fields.Count);

            w.WriteInt32(KeyTag);
            if (aliases is not null && aliases.TryGetId(entry.Tag, out var aliasId))
                w.WriteUInt32(aliasId);
            else
                w.WriteTextString(entry.Tag);

            w.WriteInt32(KeySeq);
            w.WriteUInt32(entry.Seq);

            w.WriteInt32(KeyFlags);
            var flags = ((int)entry.Intent & 0x01) | (((int)entry.Quality & 0x03) << 1);
            w.WriteInt32(flags);

            foreach (var (fieldName, fieldVal) in entry.Fields)
            {
                if (StandardTagFields.TryGetCode(fieldName, out var code))
                    w.WriteInt32(code);
                else
                    w.WriteTextString(fieldName);

                WriteFieldValue(w, fieldVal);
            }

            w.WriteEndMap();
        }

        w.WriteEndArray();
        w.WriteEndArray();
        return w.Encode();
    }

    public static TagFrame Decode(ReadOnlyMemory<byte> data, TagAliasTable? aliases = null)
    {
        var r = new CborReader(data);
        var rootLen = r.ReadStartArray();
        if (rootLen != 3) throw new InvalidDataException("tagstream.invalidRoot");
        var version = r.ReadInt32();
        if (version != ProtocolVersion) throw new InvalidDataException($"tagstream.unsupportedVersion:{version}");

        var tsMs = r.ReadInt64();
        var timestamp = DateTimeOffset.FromUnixTimeMilliseconds(tsMs);

        var count = r.ReadStartArray() ?? 0;
        var entries = new List<TagEntry>(count);

        for (var i = 0; i < count; i++)
        {
            var mapLen = r.ReadStartMap() ?? 0;
            var tag = string.Empty;
            uint seq = 0;
            var intent = TagIntent.State;
            var quality = SignalQuality.Good;
            var fields = new Dictionary<string, TagFieldValue>(Math.Max(1, mapLen - 3), StringComparer.Ordinal);

            for (var k = 0; k < mapLen; k++)
            {
                string? textKey = null;
                int? intKey = null;
                if (r.PeekState() == CborReaderState.TextString)
                    textKey = r.ReadTextString();
                else
                    intKey = r.ReadInt32();

                if (intKey == KeyTag)
                {
                    if (r.PeekState() == CborReaderState.TextString)
                    {
                        tag = r.ReadTextString();
                    }
                    else
                    {
                        var aliasId = checked((ushort)r.ReadUInt32());
                        tag = aliases is not null && aliases.TryGetTag(aliasId, out var resolved)
                            ? resolved
                            : $"#{aliasId}";
                    }
                }
                else if (intKey == KeySeq)
                {
                    seq = r.ReadUInt32();
                }
                else if (intKey == KeyFlags)
                {
                    var flags = r.ReadInt32();
                    intent = (TagIntent)(flags & 0x01);
                    quality = (SignalQuality)((flags >> 1) & 0x03);
                }
                else
                {
                    var fieldName = intKey.HasValue && StandardTagFields.TryGetName(intKey.Value, out var std)
                        ? std
                        : (textKey ?? intKey?.ToString() ?? StandardTagFields.Val);
                    fields[fieldName] = ReadFieldValue(r, fieldName);
                }
            }

            r.ReadEndMap();
            entries.Add(new TagEntry
            {
                Tag = tag,
                Seq = seq,
                Intent = intent,
                Quality = quality,
                Fields = fields,
            });
        }

        r.ReadEndArray();
        r.ReadEndArray();
        return new TagFrame(entries, timestamp);
    }

    private static void WriteFieldValue(CborWriter w, TagFieldValue v)
    {
        switch (v.Kind)
        {
            case TagValueKind.Trigger:
                w.WriteNull();
                break;

            case TagValueKind.Bool:
                w.WriteBoolean(v.BoolValue);
                break;

            case TagValueKind.Text:
                w.WriteTextString(v.TextValue ?? string.Empty);
                break;

            case TagValueKind.Bytes:
                w.WriteByteString(v.BytesValue ?? Array.Empty<byte>());
                break;

            case TagValueKind.Number:
                if (v.Unit == SignalUnit.None)
                {
                    w.WriteDouble(v.NumberValue);
                }
                else
                {
                    w.WriteStartArray(2);
                    w.WriteDouble(v.NumberValue);
                    w.WriteInt32((int)v.Unit);
                    w.WriteEndArray();
                }
                break;

            case TagValueKind.Vector:
                var vec = v.VectorValue ?? Array.Empty<float>();
                w.WriteStartArray(vec.Length);
                foreach (var f in vec) w.WriteSingle(f);
                w.WriteEndArray();
                break;

            case TagValueKind.AudioMeter:
                var m = v.MeterValue;
                var chs = m?.Channels ?? Array.Empty<AudioChannelMeter>();
                w.WriteStartArray(2 + chs.Length * 3);
                w.WriteInt32((int)(m?.Layout ?? AudioChannelLayout.Unknown));
                w.WriteInt32(chs.Length);
                foreach (var ch in chs)
                {
                    w.WriteInt32(ToCentiDb(ch.RmsDb));
                    w.WriteInt32(ToCentiDb(ch.PeakDb));
                    w.WriteInt32(ToCentiDb(ch.InputPeakDb));
                }
                w.WriteEndArray();
                break;

            default:
                w.WriteNull();
                break;
        }
    }

    private static TagFieldValue ReadFieldValue(CborReader r, string fieldName)
    {
        var state = r.PeekState();
        switch (state)
        {
            case CborReaderState.Null:
                r.ReadNull();
                return TagFieldValue.Trigger();

            case CborReaderState.Boolean:
                return TagFieldValue.FromBool(r.ReadBoolean());

            case CborReaderState.TextString:
                return TagFieldValue.FromText(r.ReadTextString());

            case CborReaderState.ByteString:
                return TagFieldValue.FromBytes(r.ReadByteString());

            case CborReaderState.UnsignedInteger:
            case CborReaderState.NegativeInteger:
                return TagFieldValue.FromNumber(r.ReadInt64());

            case CborReaderState.HalfPrecisionFloat:
            case CborReaderState.SinglePrecisionFloat:
            case CborReaderState.DoublePrecisionFloat:
                return TagFieldValue.FromNumber(r.ReadDouble());

            case CborReaderState.StartArray:
            {
                var len = r.ReadStartArray() ?? 0;
                if (fieldName == StandardTagFields.Meter && len >= 2)
                {
                    var layout = (AudioChannelLayout)r.ReadInt32();
                    var chCount = r.ReadInt32();
                    var chs = new AudioChannelMeter[chCount];
                    for (var c = 0; c < chCount; c++)
                    {
                        var rms = FromCentiDb(r.ReadInt32());
                        var peak = FromCentiDb(r.ReadInt32());
                        var inPeak = FromCentiDb(r.ReadInt32());
                        chs[c] = new AudioChannelMeter(rms, peak, inPeak);
                    }
                    r.ReadEndArray();
                    return TagFieldValue.FromMeter(new AudioMeterReading(chs, layout));
                }

                if (len == 2 && r.PeekState() is CborReaderState.HalfPrecisionFloat or CborReaderState.SinglePrecisionFloat
                        or CborReaderState.DoublePrecisionFloat or CborReaderState.UnsignedInteger or CborReaderState.NegativeInteger)
                {
                    var first = ReadDoubleScalar(r);
                    if (fieldName != StandardTagFields.Vec && fieldName != StandardTagFields.Rgbw &&
                        r.PeekState() == CborReaderState.UnsignedInteger)
                    {
                        var unit = (SignalUnit)r.ReadInt32();
                        r.ReadEndArray();
                        return TagFieldValue.FromNumber(first, unit);
                    }

                    var second = ReadDoubleScalar(r);
                    r.ReadEndArray();
                    return TagFieldValue.FromVector([(float)first, (float)second]);
                }

                var floats = new float[len];
                for (var i = 0; i < len; i++)
                    floats[i] = (float)ReadDoubleScalar(r);
                r.ReadEndArray();
                return TagFieldValue.FromVector(floats);
            }

            default:
                r.SkipValue();
                return TagFieldValue.Trigger();
        }
    }

    private static double ReadDoubleScalar(CborReader r) => r.PeekState() switch
    {
        CborReaderState.UnsignedInteger => r.ReadUInt64(),
        CborReaderState.NegativeInteger => r.ReadInt64(),
        CborReaderState.HalfPrecisionFloat => (double)r.ReadHalf(),
        CborReaderState.SinglePrecisionFloat => r.ReadSingle(),
        _ => r.ReadDouble(),
    };

    private static int ToCentiDb(float db)
        => (int)Math.Clamp(MathF.Round(db * 100f), -10000f, 3000f);

    private static float FromCentiDb(int centiDb) => centiDb / 100f;
}
