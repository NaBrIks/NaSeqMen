using System.Globalization;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;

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
        Description = "Live visual audio or level meter with peak hold, optional setpoint marker, and source filtering.",
        WidgetKind = "vu-meter",
        Inputs =
        [
            new PortDefinition
            {
                Id = "in",
                Label = "Level",
                Direction = PortDirection.Input,
                DataType = PortDataType.Number,
                Description = "Incoming numeric level measurement.",
            },
            new PortDefinition
            {
                Id = "setpoint",
                Label = "Setpoint",
                Direction = PortDirection.Input,
                DataType = PortDataType.Number,
                Description = "Target setpoint/threshold value shown as a marker on the meter without altering the live level.",
            },
        ],
        Outputs =
        [
            new PortDefinition
            {
                Id = "out",
                Label = "Pass-through",
                Direction = PortDirection.Output,
                DataType = PortDataType.Number,
                Description = "Forwards matching level messages downstream.",
            },
        ],
        Parameters =
        [
            new ParameterDefinition
            {
                Key = "sourceFilter",
                Label = "Source Filter",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = "Source name or topic (optional)",
                Inline = true,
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

    private readonly object _stateLock = new();
    private double _peak;
    private DateTimeOffset _peakSetAt;
    private DateTimeOffset _lastUpdateAt;
    private double _level;
    private double _left;
    private double _right;
    private double? _db;
    private double _raw;
    private string _source = string.Empty;
    private double? _setpoint;
    private double? _setpointRaw;
    private readonly List<string> _seenSources = [];
    private readonly HashSet<string> _seenSourceSet = new(StringComparer.OrdinalIgnoreCase);

    public override NodeTypeDescriptor Descriptor => TypeDescriptor;
    public override bool SupportsHotReload => true;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_stateLock)
        {
            _peak = 0;
            _peakSetAt = DateTimeOffset.UtcNow;
            _lastUpdateAt = _peakSetAt;
            _level = 0;
            _left = 0;
            _right = 0;
            _db = null;
            _raw = 0;
            _source = string.Empty;
            _setpoint = null;
            _setpointRaw = null;
            _seenSources.Clear();
            _seenSourceSet.Clear();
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
        if (!NumericPayloadHelper.TryExtractDouble(message.Payload, out var val))
            return;

        if (string.Equals(inputPortId, "setpoint", StringComparison.Ordinal))
        {
            var spPercent = NormalizePercent(val);
            lock (_stateLock)
            {
                _setpoint = Math.Round(spPercent, 1);
                _setpointRaw = val;
            }
            PublishCurrentState();
            return;
        }

        var inputName = TryGetStringProperty(message.Properties, "inputName");
        var candidateSource = !string.IsNullOrWhiteSpace(inputName) ? inputName.Trim() : (message.Topic ?? string.Empty).Trim();
        var addedNewSource = false;
        if (!string.IsNullOrEmpty(candidateSource))
        {
            lock (_stateLock)
            {
                if (_seenSources.Count < 48 && _seenSourceSet.Add(candidateSource))
                {
                    _seenSources.Add(candidateSource);
                    addedNewSource = true;
                }
            }
        }

        var sourceFilter = GetString("sourceFilter", "").Trim();
        if (!string.IsNullOrEmpty(sourceFilter) && !MatchesFilter(sourceFilter, inputName, message.Topic))
        {
            if (addedNewSource)
                PublishCurrentState();
            return;
        }

        var unit = GetString("unit", "%");
        var percent = NormalizePercent(val);

        var left = TryGetDoubleProperty(message.Properties, "leftPercent", out var leftVal)
            ? Math.Clamp(leftVal, 0.0, 100.0)
            : percent;
        var right = TryGetDoubleProperty(message.Properties, "rightPercent", out var rightVal)
            ? Math.Clamp(rightVal, 0.0, 100.0)
            : percent;
        double? db = TryGetDoubleProperty(message.Properties, "db", out var dbVal)
            ? Math.Round(dbVal, 1)
            : null;

        var peak = UpdatePeakHold(percent);
        var source = !string.IsNullOrEmpty(inputName) ? inputName : (message.Topic ?? string.Empty);

        lock (_stateLock)
        {
            _level = Math.Round(percent, 1);
            _left = Math.Round(left, 1);
            _right = Math.Round(right, 1);
            _peak = peak;
            _db = db;
            _raw = val;
            _source = source;
        }

        PublishCurrentState();

        var status = db.HasValue
            ? $"{db.Value.ToString("0.0", CultureInfo.InvariantCulture)} dB"
            : $"{val.ToString("0.#", CultureInfo.InvariantCulture)}{unit}";
        Context.ReportStatus(status);

        await EmitAsync("out", message.Clone(), cancellationToken);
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

    private void PublishCurrentState()
    {
        var unit = GetString("unit", "%");
        var showPeak = GetBool("showPeak", true);
        var showSetpoint = GetBool("showSetpoint", true);

        object payload;
        lock (_stateLock)
        {
            payload = new
            {
                level = _level,
                left = _left,
                right = _right,
                peak = _peak,
                db = _db,
                raw = _raw,
                unit,
                source = _source,
                setpoint = _setpoint,
                setpointRaw = _setpointRaw,
                showPeak,
                showSetpoint,
                seenSources = _seenSources.ToArray(),
            };
        }

        PublishWidgetState(payload);
    }

    private double UpdatePeakHold(double percent)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_stateLock)
        {
            if (percent >= _peak)
            {
                _peak = percent;
                _peakSetAt = now;
                _lastUpdateAt = now;
            }
            else
            {
                var holdElapsed = (now - _peakSetAt).TotalSeconds;
                if (holdElapsed >= PeakHoldSeconds)
                {
                    var dt = Math.Max(0.0, (now - _lastUpdateAt).TotalSeconds);
                    _peak = Math.Max(percent, _peak - dt * PeakDecayPerSecond);
                    if (_peak <= percent)
                    {
                        _peak = percent;
                        _peakSetAt = now;
                    }
                }

                _lastUpdateAt = now;
            }

            return Math.Round(_peak, 1);
        }
    }

    private static bool MatchesFilter(string filter, string? inputName, string? topic)
    {
        if (!string.IsNullOrEmpty(inputName) && inputName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrEmpty(topic) && topic.Contains(filter, StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static string? TryGetStringProperty(Dictionary<string, object?> props, string key)
    {
        if (!props.TryGetValue(key, out var raw) || raw is null)
            return null;
        return raw as string ?? raw.ToString();
    }

    private static bool TryGetDoubleProperty(Dictionary<string, object?> props, string key, out double value)
    {
        if (props.TryGetValue(key, out var raw))
            return NumericPayloadHelper.TryExtractDouble(raw, out value);

        value = 0;
        return false;
    }
}
