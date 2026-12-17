using System.Globalization;
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Core.Tags;

namespace NaSeqMen.Nodes.Controls;

public sealed class VirtualSliderNode : NodeBase
{
    public static readonly NodeTypeDescriptor TypeDescriptor = new()
    {
        TypeId = "controls.slider",
        DisplayName = "Virtual Slider",
        Category = "Controls",
        Color = "#db2777",
        Description = "Analog fader/slider bound to a Tag + Field on the Tag Bus, with automatic bidirectional feedback sync.",
        WidgetKind = "slider",
        Inputs =
        [
            new PortDefinition
            {
                Id = "set",
                Label = "Set Value",
                Direction = PortDirection.Input,
                DataType = PortDataType.Tags,
                Description = "External feedback input (filtered by Tag) to update slider position without causing a loop.",
            },
        ],
        Outputs =
        [
            new PortDefinition
            {
                Id = "value",
                Label = "Value",
                Direction = PortDirection.Output,
                DataType = PortDataType.Tags,
                Description = "Emits a Command TagFrame whenever adjusted by the user.",
            },
        ],
        Parameters =
        [
            new ParameterDefinition
            {
                Key = "tag",
                Label = "Tag",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = "Tag or wildcard (e.g. obs1/Mic_Aux)",
                Inline = true,
            },
            new ParameterDefinition
            {
                Key = "field",
                Label = "Field",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = "Auto (vol / val)",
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
                Key = "step",
                Label = "Step",
                Kind = ParameterKind.Number,
                DefaultValue = 1,
                Inline = false,
            },
            new ParameterDefinition
            {
                Key = "defaultValue",
                Label = "Initial",
                Kind = ParameterKind.Number,
                DefaultValue = 75,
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
        ],
    };

    private double _value;
    private uint _seq;

    public override NodeTypeDescriptor Descriptor => TypeDescriptor;
    public override bool SupportsHotReload => true;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        var (min, max, step, unit) = ReadConfig();
        _value = Math.Clamp(GetNumber("defaultValue", 75), min, max);
        PublishSliderState(_value, min, max, step, unit);
        Context.ReportStatus(FormatStatus(_value, unit));
        return Task.CompletedTask;
    }

    public override Task OnParametersUpdatedAsync(CancellationToken cancellationToken)
    {
        var (min, max, step, unit) = ReadConfig();
        _value = Math.Clamp(_value, min, max);
        PublishSliderState(_value, min, max, step, unit);
        Context.ReportStatus(FormatStatus(_value, unit));
        return Task.CompletedTask;
    }

    public override Task OnInputAsync(string inputPortId, FlowMessage message, CancellationToken cancellationToken)
    {
        if (!string.Equals(inputPortId, "set", StringComparison.Ordinal))
            return Task.CompletedTask;
        if (string.Equals(message.OriginNodeId, Context.NodeId, StringComparison.Ordinal))
            return Task.CompletedTask;

        var frame = message.ResolveTagFrame();
        var tagFilter = GetString("tag", "").Trim();
        if (!frame.TryFind(tagFilter, out var matched))
            return Task.CompletedTask;

        var fieldFilter = GetString("field", "").Trim();
        TagFieldValue fv = default;
        var found = !string.IsNullOrEmpty(fieldFilter)
            ? matched.TryGetField(fieldFilter, out fv)
            : (matched.TryGetField(StandardTagFields.Vol, out fv) || matched.TryGetField(StandardTagFields.Val, out fv));

        if (!found || !fv.TryGetDouble(out var incoming))
            return Task.CompletedTask;

        var (min, max, step, unit) = ReadConfig();
        var targetUnit = SignalUnitExtensions.Parse(unit);
        var converted = SignalUnitExtensions.ConvertScale(incoming, fv.Unit, targetUnit, min, max);
        _value = Math.Clamp(Math.Round(converted, 2), min, max);
        PublishSliderState(_value, min, max, step, unit);
        Context.ReportStatus(FormatStatus(_value, unit));
        return Task.CompletedTask;
    }

    public override async Task OnInteractAsync(string action, JsonElement? data, CancellationToken cancellationToken)
    {
        if (!string.Equals(action, "change", StringComparison.OrdinalIgnoreCase))
            return;

        if (!TryExtractInteractionValue(data, out var rawValue))
            return;

        var (min, max, step, unit) = ReadConfig();
        _value = Math.Clamp(rawValue, min, max);
        PublishSliderState(_value, min, max, step, unit);
        Context.ReportStatus(FormatStatus(_value, unit));

        var rawTag = GetString("tag", "").Trim();
        var rawField = GetString("field", "").Trim();
        var effectiveTag = string.IsNullOrEmpty(rawTag) ? $"slider/{Context.NodeId}" : rawTag;
        var effectiveField = !string.IsNullOrEmpty(rawField)
            ? rawField
            : (rawTag.Contains('/') ? StandardTagFields.Vol : StandardTagFields.Val);

        var signalUnit = SignalUnitExtensions.Parse(unit);
        var frame = TagFrame.Single(
            effectiveTag,
            effectiveField,
            TagFieldValue.FromNumber(_value, signalUnit),
            TagIntent.Command,
            unchecked(++_seq));

        await EmitAsync("value", FlowMessage.FromFrame(frame, Context.NodeId), cancellationToken);
    }

    private (double Min, double Max, double Step, string Unit) ReadConfig()
    {
        var rawMin = GetNumber("min", 0);
        var rawMax = GetNumber("max", 100);
        var min = Math.Min(rawMin, rawMax);
        var max = Math.Max(rawMin, rawMax);
        var step = GetNumber("step", 1);
        if (!double.IsFinite(step) || step <= 0)
            step = 1;
        var unit = GetString("unit", "%");
        return (min, max, step, unit);
    }

    private void PublishSliderState(double value, double min, double max, double step, string unit)
    {
        var tag = GetString("tag", "").Trim();
        PublishWidgetState(new { value, min, max, step, unit, tag });
    }

    private static string FormatStatus(double value, string unit)
        => $"{value.ToString("0.##", CultureInfo.InvariantCulture)}{unit}";

    private static bool TryExtractInteractionValue(JsonElement? data, out double value)
    {
        value = 0;
        if (!data.HasValue)
            return false;

        var element = data.Value;
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("value", out var prop))
            return NumericPayloadHelper.TryExtractDouble(prop, out value);

        return NumericPayloadHelper.TryExtractDouble(element, out value);
    }
}
