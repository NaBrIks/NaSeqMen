using System.Collections.Frozen;

namespace NaSeqMen.Core.Tags;

/// <summary>Intent direction of a tag sample inside a frame.</summary>
public enum TagIntent : byte
{
    /// <summary>Confirmed state or live telemetry reported by a source.</summary>
    State = 0,

    /// <summary>Desired target or action command sent toward a consumer/device.</summary>
    Command = 1,
}

/// <summary>Health/validity quality flag for a tag sample.</summary>
public enum SignalQuality : byte
{
    Good = 0,
    Silent = 1,
    Stale = 2,
    Unavailable = 3,
}

/// <summary>Strongly-typed value discriminator for fields inside a TagEntry.</summary>
public enum TagValueKind : byte
{
    Trigger = 0,
    Number = 1,
    Bool = 2,
    Text = 3,
    Vector = 4,
    AudioMeter = 5,
    Bytes = 6,
}

/// <summary>Standard engineering units carried by numeric/vector fields.</summary>
public enum SignalUnit : byte
{
    None = 0,
    Percent = 1,
    Db = 2,
    Dbfs = 3,
    Linear = 4,
    Normalized = 5,
    Midi7 = 6,
    Midi14 = 7,
    Hz = 8,
    Ms = 9,
    Seconds = 10,
    Deg = 11,
    Steps = 12,
    Dmx8 = 13,
    Celsius = 14,
}

/// <summary>Standard SMPTE / ITU-R BS.775 speaker channel layouts.</summary>
public enum AudioChannelLayout : byte
{
    Unknown = 0,
    Mono = 1,
    Stereo = 2,
    Lcr = 3,
    Quad = 4,
    Surround51 = 6,
    Surround71 = 8,
}

/// <summary>Per-channel multi-component audio meter measurements in dBFS (-100 = digital silence).</summary>
public readonly record struct AudioChannelMeter(float RmsDb, float PeakDb, float InputPeakDb);

/// <summary>N-channel audio meter snapshot with SMPTE/ITU-R layout metadata.</summary>
public sealed record AudioMeterReading(AudioChannelMeter[] Channels, AudioChannelLayout Layout = AudioChannelLayout.Unknown)
{
    public const float SilenceDb = -100.0f;

    public float MaxPeakDb
    {
        get
        {
            if (Channels.Length == 0) return SilenceDb;
            var max = SilenceDb;
            foreach (var ch in Channels)
            {
                if (ch.PeakDb > max) max = ch.PeakDb;
            }
            return max;
        }
    }

    public float MaxRmsDb
    {
        get
        {
            if (Channels.Length == 0) return SilenceDb;
            var max = SilenceDb;
            foreach (var ch in Channels)
            {
                if (ch.RmsDb > max) max = ch.RmsDb;
            }
            return max;
        }
    }

    public static AudioChannelLayout InferLayout(int channelCount) => channelCount switch
    {
        1 => AudioChannelLayout.Mono,
        2 => AudioChannelLayout.Stereo,
        3 => AudioChannelLayout.Lcr,
        4 => AudioChannelLayout.Quad,
        6 => AudioChannelLayout.Surround51,
        8 => AudioChannelLayout.Surround71,
        _ => AudioChannelLayout.Unknown,
    };

    public static string GetChannelShortLabel(AudioChannelLayout layout, int index, int totalCount)
    {
        var eff = layout == AudioChannelLayout.Unknown ? InferLayout(totalCount) : layout;
        return eff switch
        {
            AudioChannelLayout.Mono => index == 0 ? "M" : $"C{index + 1}",
            AudioChannelLayout.Stereo => index switch { 0 => "L", 1 => "R", _ => $"C{index + 1}" },
            AudioChannelLayout.Lcr => index switch { 0 => "L", 1 => "R", 2 => "C", _ => $"C{index + 1}" },
            AudioChannelLayout.Quad => index switch { 0 => "FL", 1 => "FR", 2 => "BL", 3 => "BR", _ => $"C{index + 1}" },
            AudioChannelLayout.Surround51 => index switch
            {
                0 => "FL", 1 => "FR", 2 => "C", 3 => "LFE", 4 => "BL", 5 => "BR", _ => $"C{index + 1}"
            },
            AudioChannelLayout.Surround71 => index switch
            {
                0 => "FL", 1 => "FR", 2 => "C", 3 => "LFE", 4 => "BL", 5 => "BR", 6 => "SL", 7 => "SR", _ => $"C{index + 1}"
            },
            _ => (index + 1).ToString(),
        };
    }
}

public static class SignalUnitExtensions
{
    public const double VuFloorDb = -60.0;

    public static string ToSymbol(this SignalUnit unit) => unit switch
    {
        SignalUnit.Percent => "%",
        SignalUnit.Db => "dB",
        SignalUnit.Dbfs => "dBFS",
        SignalUnit.Linear => "x",
        SignalUnit.Normalized => "norm",
        SignalUnit.Midi7 => "midi7",
        SignalUnit.Midi14 => "midi14",
        SignalUnit.Hz => "Hz",
        SignalUnit.Ms => "ms",
        SignalUnit.Seconds => "s",
        SignalUnit.Deg => "°",
        SignalUnit.Steps => "step",
        SignalUnit.Dmx8 => "dmx",
        SignalUnit.Celsius => "°C",
        _ => string.Empty,
    };

    public static SignalUnit Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return SignalUnit.None;
        return raw.Trim().ToLowerInvariant() switch
        {
            "%" or "percent" or "pct" => SignalUnit.Percent,
            "db" => SignalUnit.Db,
            "dbfs" => SignalUnit.Dbfs,
            "x" or "mul" or "linear" => SignalUnit.Linear,
            "norm" or "normalized" => SignalUnit.Normalized,
            "midi7" => SignalUnit.Midi7,
            "midi14" => SignalUnit.Midi14,
            "hz" => SignalUnit.Hz,
            "ms" => SignalUnit.Ms,
            "s" or "sec" or "seconds" => SignalUnit.Seconds,
            "°" or "deg" => SignalUnit.Deg,
            "step" or "steps" => SignalUnit.Steps,
            "dmx" or "dmx8" => SignalUnit.Dmx8,
            "°c" or "c" or "celsius" => SignalUnit.Celsius,
            _ => SignalUnit.None,
        };
    }

    public static double MulToDb(double mul)
        => mul <= 0.000001 ? AudioMeterReading.SilenceDb : Math.Round(20.0 * Math.Log10(mul), 2);

    public static double DbToMul(double db)
        => db <= AudioMeterReading.SilenceDb + 0.05 ? 0.0 : Math.Pow(10.0, db / 20.0);

    public static double DbToVuPercent(double db)
        => Math.Round(Math.Clamp((db - VuFloorDb) / (-VuFloorDb) * 100.0, 0.0, 100.0), 1);

    public static double VuPercentToDb(double percent)
    {
        var clamped = Math.Clamp(percent, 0.0, 100.0);
        return clamped <= 0.001 ? AudioMeterReading.SilenceDb : Math.Round(VuFloorDb + clamped / 100.0 * (-VuFloorDb), 2);
    }

    public static double ConvertScale(double value, SignalUnit fromUnit, SignalUnit toUnit, double min = 0.0, double max = 100.0)
    {
        if (fromUnit == toUnit) return value;
        var fromDb = fromUnit is SignalUnit.Db or SignalUnit.Dbfs;
        var toDb = toUnit is SignalUnit.Db or SignalUnit.Dbfs;

        if (fromDb && toUnit == SignalUnit.Percent)
            return DbToVuPercent(value);
        if (fromUnit == SignalUnit.Percent && toDb)
            return VuPercentToDb(value);
        if (fromDb && toUnit == SignalUnit.Linear)
            return DbToMul(value);
        if (fromUnit == SignalUnit.Linear && toDb)
            return MulToDb(value);
        if (fromDb && toDb)
            return value;
        if (fromUnit == SignalUnit.None && toUnit == SignalUnit.Percent)
            return value;
        if (fromUnit == SignalUnit.None && toDb && value >= 0.0 && value <= 100.0 && min >= -100.0)
            return value;

        return value;
    }
}

/// <summary>Standard hot field names and their compact 1-byte CBOR integer codes (10..26).</summary>
public static class StandardTagFields
{
    public const string Val = "val";
    public const string Vol = "vol";
    public const string Mute = "mute";
    public const string Meter = "meter";
    public const string Pan = "pan";
    public const string Tilt = "tilt";
    public const string Dimmer = "dimmer";
    public const string Rgbw = "rgbw";
    public const string Vec = "vec";
    public const string Dmx = "dmx";
    public const string Active = "active";
    public const string State = "state";
    public const string Duration = "duration";
    public const string Solo = "solo";
    public const string Arm = "arm";
    public const string Touch = "touch";
    public const string Delta = "delta";

    private static readonly FrozenDictionary<string, int> NameToCode = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [Val] = 10,
        [Vol] = 11,
        [Mute] = 12,
        [Meter] = 13,
        [Pan] = 14,
        [Tilt] = 15,
        [Dimmer] = 16,
        [Rgbw] = 17,
        [Vec] = 18,
        [Dmx] = 19,
        [Active] = 20,
        [State] = 21,
        [Duration] = 22,
        [Solo] = 23,
        [Arm] = 24,
        [Touch] = 25,
        [Delta] = 26,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<int, string> CodeToName = NameToCode
        .ToFrozenDictionary(kv => kv.Value, kv => kv.Key);

    public static bool TryGetCode(string name, out int code) => NameToCode.TryGetValue(name, out code);
    public static bool TryGetName(int code, out string name) => CodeToName.TryGetValue(code, out name!);
}
