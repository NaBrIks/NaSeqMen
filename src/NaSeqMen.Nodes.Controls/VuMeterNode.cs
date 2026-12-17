using System.Globalization;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Core.Tags;

namespace NaSeqMen.Nodes.Controls;

public sealed class VuMeterNode : NodeBase
{
    private const double PeakHoldSeconds = 1.2;
    private const double PeakDecayPerSecond = 80.0;

    public static readonly NodeTypeDescriptor TypeDescriptor = new()
    {
        TypeId = "controls.vu-meter",
        DisplayName = "VU Meter",
        Category = "Controls",
        Color = "#059669",
        Description = "Live multi-channel audio or level meter on the Tag Bus with RMS/Peak/InPeak, peak hold, setpoint marker, and MQTT-style tag filter.",
        WidgetKind = "vu-meter",
        Inputs =
        [
            new PortDefinition
            {
                Id = "in",
                Label = "Signal",
                Direction = PortDirection.Input,
                DataType = PortDataType.Tags,
                Description = "Incoming TagFrame (audio meter or numeric level).",
            },
            new PortDefinition
            {
                Id = "setpoint",
                Label = "Setpoint",
                Direction = PortDirection.Input,
                DataType = PortDataType.Tags,
                Description = "Target setpoint/threshold shown across all meter bars without altering live levels.",
            },
        ],
        Outputs =
        [
            new PortDefinition
            {
                Id = "out",
                Label = "Pass-through",
                Direction = PortDirection.Output,
                DataType = PortDataType.Tags,
                Description = "Forwards the matched 1-entry TagFrame downstream.",
            },
        ],
        Parameters =
        [
            new ParameterDefinition
            {
                Key = "tag",
                Label = "Tag Filter",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = "Tag or wildcard (empty = first in frame)",
                Inline = true,
            },
            new ParameterDefinition
            {
                Key = "field",
                Label = "Field",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = "Auto (meter / val)",
                Inline = false,
            },
            new ParameterDefinition
            {
                Key = "min",
                Label = "Min",
                Kind = ParameterKind.Number,
                DefaultValue = 0,
                Inline = false,
            },
            new ParameterDefinition
            {
                Key = "max",
                Label = "Max",
                Kind = ParameterKind.Number,
                DefaultValue = 100,
                Inline = false,
            },
            new ParameterDefinition
            {
                Key = "unit",
                Label = "Unit",
                Kind = ParameterKind.String,
                DefaultValue = "%",
                Inline = false,
            },
            new ParameterDefinition
            {
                Key = "showPeak",
                Label = "Show Peak Hold",
                Kind = ParameterKind.Boolean,
                DefaultValue = true,
                Inline = false,
            },
            new ParameterDefinition
            {
                Key = "showSetpoint",
                Label = "Show Setpoint Marker",
                Kind = ParameterKind.Boolean,
                DefaultValue = true,
                Inline = false,
            },
        ],
    };

    private sealed record ChannelViewModel(double Rms, double Peak, double InPeak, double Hold, string Label);

    private readonly object _stateLock = new();
    private readonly List<double> _chPeaks = [];
    private readonly List<DateTimeOffset> _chPeakSetAt = [];
    private readonly List<DateTimeOffset> _chLastAt = [];
    private ChannelViewModel[] _channels = [];
    private double _level;
    private double _peak;
    private double? _db;
    private double _raw;
    private string _tag = string.Empty;
    private string _source = string.Empty;
    private string _layout = "stereo";
    private double? _setpoint;
    private string? _setpointText;
    private readonly List<string> _seenTags = [];
    private readonly HashSet<string> _seenTagSet = new(StringComparer.OrdinalIgnoreCase);

    public override NodeTypeDescriptor Descriptor => TypeDescriptor;
    public override bool SupportsHotReload => true;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_stateLock)
        {
            _chPeaks.Clear();
            _chPeakSetAt.Clear();
            _chLastAt.Clear();
            _channels = [];
            _level = 0;
            _peak = 0;
            _db = null;
            _raw = 0;
            _tag = string.Empty;
            _source = string.Empty;
            _layout = "stereo";
            _setpoint = null;
            _setpointText = null;
            _seenTags.Clear();
            _seenTagSet.Clear();
        }

        PublishCurrentState();
        return Task.CompletedTask;
    }

    public override Task OnParametersUpdatedAsync(CancellationToken cancellationToken)
    {
        PublishCurrentState();
        return Task.CompletedTask;
    }

    public override async Task OnInputAsync(string inputPortId, FlowMessage message, CancellationToken cancellationToken)
    {
        var frame = message.ResolveTagFrame();
        if (frame.Entries.Count == 0)
            return;

        var addedTag = false;
        lock (_stateLock)
        {
            foreach (var candidate in frame.Entries)
            {
                if (!string.IsNullOrWhiteSpace(candidate.Tag) && _seenTags.Count < 64 && _seenTagSet.Add(candidate.Tag))
                {
                    _seenTags.Add(candidate.Tag);
                    addedTag = true;
                }
            }
        }

        var tagFilter = GetString("tag", "").Trim();
        var fieldFilter = GetString("field", "").Trim();

        if (!frame.TryFind(tagFilter, out var matched))
        {
            if (addedTag) PublishCurrentState();
            return;
        }

        if (string.Equals(inputPortId, "setpoint", StringComparison.Ordinal))
        {
            TagFieldValue spVal = default;
            var hasSp = !string.IsNullOrEmpty(fieldFilter)
                ? matched.TryGetField(fieldFilter, out spVal)
                : (matched.TryGetField(StandardTagFields.Vol, out spVal) || matched.TryGetField(StandardTagFields.Val, out spVal));

            if (hasSp && spVal.TryGetDouble(out var spNum))
                UpdateSetpoint(spNum, spVal.Unit);
            return;
        }

        // Inline setpoint extraction if a multi-field TagEntry carries vol alongside meter
        if (!string.Equals(fieldFilter, StandardTagFields.Vol, StringComparison.OrdinalIgnoreCase) &&
            matched.TryGetField(StandardTagFields.Vol, out var inlineVol) &&
            inlineVol.TryGetDouble(out var inlineVolNum))
        {
            UpdateSetpoint(inlineVolNum, inlineVol.Unit);
        }

        TagFieldValue primary = default;
        var hasPrimary = !string.IsNullOrEmpty(fieldFilter)
            ? matched.TryGetField(fieldFilter, out primary)
            : (matched.TryGetField(StandardTagFields.Meter, out primary) || matched.TryGetField(StandardTagFields.Val, out primary));

        if (!hasPrimary)
            return;

        var displayLabel = ExtractDisplayLabel(matched.Tag);
        var unit = GetString("unit", "%");

        if (primary.Kind == TagValueKind.AudioMeter && primary.MeterValue is { } meter)
        {
            var chCount = meter.Channels.Length;
            var chViews = new ChannelViewModel[chCount];
            double maxPeakPct = 0;
            double maxHoldPct = 0;

            for (var i = 0; i < chCount; i++)
            {
                var ch = meter.Channels[i];
                var rmsPct = SignalUnitExtensions.DbToVuPercent(ch.RmsDb);
                var peakPct = SignalUnitExtensions.DbToVuPercent(ch.PeakDb);
                var inPeakPct = SignalUnitExtensions.DbToVuPercent(ch.InputPeakDb);
                var holdPct = UpdateChannelPeakHold(i, peakPct);
                var chLbl = AudioMeterReading.GetChannelShortLabel(meter.Layout, i, chCount);
                chViews[i] = new ChannelViewModel(rmsPct, peakPct, inPeakPct, holdPct, chLbl);
                if (peakPct > maxPeakPct) maxPeakPct = peakPct;
                if (holdPct > maxHoldPct) maxHoldPct = holdPct;
            }

            var effLayout = meter.Layout == AudioChannelLayout.Unknown ? AudioMeterReading.InferLayout(chCount) : meter.Layout;
            var maxDb = Math.Round((double)meter.MaxPeakDb, 1);

            lock (_stateLock)
            {
                _channels = chViews;
                _level = Math.Round(maxPeakPct, 1);
                _peak = Math.Round(maxHoldPct, 1);
                _db = maxDb;
                _raw = maxDb;
                _tag = matched.Tag;
                _source = displayLabel;
                _layout = effLayout.ToString().ToLowerInvariant();
            }

            PublishCurrentState();
            Context.ReportStatus($"{maxDb.ToString("0.0", CultureInfo.InvariantCulture)} dB");
            await EmitAsync("out", FlowMessage.FromFrame(new TagFrame([matched], frame.Timestamp), Context.NodeId), cancellationToken);
            return;
        }

        if (primary.TryGetDouble(out var scalar))
        {
            var isDb = primary.Unit is SignalUnit.Db or SignalUnit.Dbfs;
            var pct = isDb ? SignalUnitExtensions.DbToVuPercent(scalar) : NormalizePercent(scalar);
            var hold = UpdateChannelPeakHold(0, pct);
            var chView = new ChannelViewModel(pct, pct, pct, hold, "M");
            double? dbOpt = isDb ? Math.Round(scalar, 1) : null;

            lock (_stateLock)
            {
                _channels = [chView];
                _level = Math.Round(pct, 1);
                _peak = Math.Round(hold, 1);
                _db = dbOpt;
                _raw = scalar;
                _tag = matched.Tag;
                _source = displayLabel;
                _layout = "mono";
            }

            PublishCurrentState();
            var status = dbOpt.HasValue
                ? $"{dbOpt.Value.ToString("0.0", CultureInfo.InvariantCulture)} dB"
                : $"{scalar.ToString("0.#", CultureInfo.InvariantCulture)}{unit}";
            Context.ReportStatus(status);
            await EmitAsync("out", FlowMessage.FromFrame(new TagFrame([matched], frame.Timestamp), Context.NodeId), cancellationToken);
        }
    }

    private void UpdateSetpoint(double value, SignalUnit incomingUnit)
    {
        var isDb = incomingUnit is SignalUnit.Db or SignalUnit.Dbfs;
        var spPercent = isDb ? SignalUnitExtensions.DbToVuPercent(value) : NormalizePercent(value);
        var unitSuffix = incomingUnit != SignalUnit.None ? incomingUnit.ToSymbol() : GetString("unit", "%");
        var text = isDb
            ? $"{value.ToString("0.0", CultureInfo.InvariantCulture)} dB"
            : $"{value.ToString("0.#", CultureInfo.InvariantCulture)}{unitSuffix}";

        lock (_stateLock)
        {
            _setpoint = Math.Round(spPercent, 1);
            _setpointText = text;
        }
        PublishCurrentState();
    }

    private double NormalizePercent(double val)
    {
        var min = GetNumber("min", 0);
        var max = GetNumber("max", 100);
        var span = max - min;
        return Math.Abs(span) < 1e-12
            ? (val >= max ? 100.0 : 0.0)
            : Math.Clamp((val - min) / span * 100.0, 0.0, 100.0);
    }

    private double UpdateChannelPeakHold(int index, double percent)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_stateLock)
        {
            while (_chPeaks.Count <= index)
            {
                _chPeaks.Add(0);
                _chPeakSetAt.Add(now);
                _chLastAt.Add(now);
            }

            var current = _chPeaks[index];
            if (percent >= current)
            {
                current = percent;
                _chPeakSetAt[index] = now;
            }
            else
            {
                if ((now - _chPeakSetAt[index]).TotalSeconds >= PeakHoldSeconds)
                {
                    var dt = Math.Max(0.0, (now - _chLastAt[index]).TotalSeconds);
                    current = Math.Max(percent, current - dt * PeakDecayPerSecond);
                    if (current <= percent)
                    {
                        current = percent;
                        _chPeakSetAt[index] = now;
                    }
                }
            }

            _chPeaks[index] = current;
            _chLastAt[index] = now;
            return Math.Round(current, 1);
        }
    }

    private void PublishCurrentState()
    {
        var unit = GetString("unit", "%");
        var showPeak = GetBool("showPeak", true);
        var showSetpoint = GetBool("showSetpoint", true);
        var configuredTag = GetString("tag", "").Trim();

        object payload;
        lock (_stateLock)
        {
            payload = new
            {
                level = _level,
                peak = _peak,
                db = _db,
                raw = _raw,
                unit,
                tag = string.IsNullOrEmpty(_tag) ? configuredTag : _tag,
                source = string.IsNullOrEmpty(_source) ? ExtractDisplayLabel(configuredTag) : _source,
                layout = _layout,
                channels = _channels.Select(c => new
                {
                    rms = c.Rms,
                    peak = c.Peak,
                    inPeak = c.InPeak,
                    hold = c.Hold,
                    label = c.Label,
                }).ToArray(),
                setpoint = _setpoint,
                setpointText = _setpointText,
                showPeak,
                showSetpoint,
                seenTags = _seenTags.ToArray(),
            };
        }

        PublishWidgetState(payload);
    }

    private static string ExtractDisplayLabel(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return string.Empty;
        var slash = tag.LastIndexOf('/');
        return slash >= 0 ? tag[(slash + 1)..] : tag;
    }
}
