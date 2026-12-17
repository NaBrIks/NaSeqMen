using System.Globalization;

namespace NaSeqMen.Core.Tags;

/// <summary>Box-free value container for a single field inside a TagEntry.</summary>
public readonly struct TagFieldValue
{
    public TagValueKind Kind { get; init; }
    public SignalUnit Unit { get; init; }
    public double NumberValue { get; init; }
    public bool BoolValue { get; init; }
    public string? TextValue { get; init; }
    public float[]? VectorValue { get; init; }
    public AudioMeterReading? MeterValue { get; init; }
    public byte[]? BytesValue { get; init; }

    public static TagFieldValue Trigger(string? action = null) => new()
    {
        Kind = TagValueKind.Trigger,
        TextValue = string.IsNullOrEmpty(action) ? null : action,
    };

    public static TagFieldValue FromNumber(double value, SignalUnit unit = SignalUnit.None) => new()
    {
        Kind = TagValueKind.Number,
        Unit = unit,
        NumberValue = value,
    };

    public static TagFieldValue FromBool(bool value) => new()
    {
        Kind = TagValueKind.Bool,
        BoolValue = value,
    };

    public static TagFieldValue FromText(string? value) => new()
    {
        Kind = TagValueKind.Text,
        TextValue = value ?? string.Empty,
    };

    public static TagFieldValue FromVector(float[] values, SignalUnit unit = SignalUnit.None) => new()
    {
        Kind = TagValueKind.Vector,
        Unit = unit,
        VectorValue = values,
    };

    public static TagFieldValue FromMeter(AudioMeterReading meter) => new()
    {
        Kind = TagValueKind.AudioMeter,
        Unit = SignalUnit.Dbfs,
        MeterValue = meter,
    };

    public static TagFieldValue FromBytes(byte[] bytes, SignalUnit unit = SignalUnit.None) => new()
    {
        Kind = TagValueKind.Bytes,
        Unit = unit,
        BytesValue = bytes,
    };

    public bool TryGetDouble(out double value)
    {
        switch (Kind)
        {
            case TagValueKind.Number:
                value = NumberValue;
                return true;
            case TagValueKind.Bool:
                value = BoolValue ? 1.0 : 0.0;
                return true;
            case TagValueKind.AudioMeter when MeterValue is { } m:
                value = m.MaxPeakDb;
                return true;
            case TagValueKind.Text when double.TryParse(TextValue, NumberStyles.Float, CultureInfo.InvariantCulture, out value):
                return true;
            default:
                value = 0;
                return false;
        }
    }

    public bool TryGetBool(out bool value)
    {
        switch (Kind)
        {
            case TagValueKind.Bool:
                value = BoolValue;
                return true;
            case TagValueKind.Number:
                value = NumberValue != 0;
                return true;
            case TagValueKind.Text when bool.TryParse(TextValue?.Trim(), out value):
                return true;
            case TagValueKind.Text when string.Equals(TextValue?.Trim(), "on", StringComparison.OrdinalIgnoreCase):
                value = true;
                return true;
            case TagValueKind.Text when string.Equals(TextValue?.Trim(), "off", StringComparison.OrdinalIgnoreCase):
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }

    public object? ToPlainObject() => Kind switch
    {
        TagValueKind.Trigger => TextValue ?? "trigger",
        TagValueKind.Number => NumberValue,
        TagValueKind.Bool => BoolValue,
        TagValueKind.Text => TextValue ?? string.Empty,
        TagValueKind.Vector => VectorValue ?? Array.Empty<float>(),
        TagValueKind.Bytes => BytesValue ?? Array.Empty<byte>(),
        TagValueKind.AudioMeter when MeterValue is { } m => new
        {
            layout = m.Layout.ToString().ToLowerInvariant(),
            maxPeakDb = m.MaxPeakDb,
            maxRmsDb = m.MaxRmsDb,
            channels = m.Channels.Select(c => new { rmsDb = c.RmsDb, peakDb = c.PeakDb, inPeakDb = c.InputPeakDb }).ToArray(),
        },
        _ => null,
    };
}
