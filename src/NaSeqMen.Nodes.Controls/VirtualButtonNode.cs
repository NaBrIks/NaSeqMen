using System.Globalization;
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Core.Tags;

namespace NaSeqMen.Nodes.Controls;

public sealed class VirtualButtonNode : NodeBase
{
    public static readonly NodeTypeDescriptor TypeDescriptor = new()
    {
        TypeId = "controls.button",
        DisplayName = "Virtual Button",
        Category = "Controls",
        Color = "#d97706",
        Description = "Momentary or toggle button bound to a Tag + Field on the Tag Bus, with external feedback sync.",
        WidgetKind = "button",
        SupportsManualTrigger = true,
        Inputs =
        [
            new PortDefinition
            {
                Id = "set",
                Label = "Set State",
                Direction = PortDirection.Input,
                DataType = PortDataType.Tags,
                Description = "Feedback input (filtered by Tag) to sync visual state without re-emitting.",
            },
        ],
        Outputs =
        [
            new PortDefinition
            {
                Id = "press",
                Label = "Press",
                Direction = PortDirection.Output,
                DataType = PortDataType.Tags,
                Description = "Emits a Command TagFrame on button press or toggle.",
            },
            new PortDefinition
            {
                Id = "release",
                Label = "Release",
                Direction = PortDirection.Output,
                DataType = PortDataType.Tags,
                Description = "Emits a Command TagFrame on button release in momentary mode.",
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
                Placeholder = "Auto (val / mute)",
                Inline = false,
            },
            new ParameterDefinition
            {
                Key = "buttonLabel",
                Label = "Button Text",
                Kind = ParameterKind.String,
                DefaultValue = "Press",
                Inline = true,
            },
            new ParameterDefinition
            {
                Key = "mode",
                Label = "Mode",
                Kind = ParameterKind.Select,
                DefaultValue = "momentary",
                Inline = true,
                Options =
                [
                    new ParameterOption("momentary", "Momentary"),
                    new ParameterOption("toggle", "Toggle"),
                ],
            },
            new ParameterDefinition
            {
                Key = "payload",
                Label = "On / Press Payload",
                Kind = ParameterKind.String,
                DefaultValue = "toggle",
                Inline = false,
                Description = "Supports toggle, true/false, number, or string",
            },
            new ParameterDefinition
            {
                Key = "offPayload",
                Label = "Off Payload",
                Kind = ParameterKind.String,
                DefaultValue = "false",
                Inline = false,
            },
        ],
    };

    private bool _isOn;
    private uint _seq;

    public override NodeTypeDescriptor Descriptor => TypeDescriptor;
    public override bool SupportsHotReload => true;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _isOn = false;
        PublishState(_isOn);
        return Task.CompletedTask;
    }

    public override Task OnParametersUpdatedAsync(CancellationToken cancellationToken)
    {
        PublishState(_isOn);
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
            : (matched.TryGetField(StandardTagFields.Mute, out fv)
               || matched.TryGetField(StandardTagFields.Active, out fv)
               || matched.TryGetField(StandardTagFields.Val, out fv));

        if (!found)
            return Task.CompletedTask;

        bool nextOn;
        if (fv.Kind == TagValueKind.Text)
        {
            var onText = GetString("payload", "toggle").Trim();
            if (fv.TryGetBool(out var parsedBool))
                nextOn = parsedBool;
            else
                nextOn = string.Equals(fv.TextValue?.Trim(), onText, StringComparison.OrdinalIgnoreCase);
        }
        else if (!fv.TryGetBool(out nextOn))
        {
            return Task.CompletedTask;
        }

        _isOn = nextOn;
        PublishState(_isOn);
        Context.ReportStatus(_isOn ? "ON" : "OFF");
        return Task.CompletedTask;
    }

    public override Task OnManualTriggerAsync(FlowMessage? message, CancellationToken cancellationToken)
        => HandlePressAsync(cancellationToken);

    public override Task OnInteractAsync(string action, JsonElement? data, CancellationToken cancellationToken)
    {
        if (string.Equals(action, "press", StringComparison.OrdinalIgnoreCase)
            || string.Equals(action, "click", StringComparison.OrdinalIgnoreCase))
        {
            return HandlePressAsync(cancellationToken);
        }

        if (string.Equals(action, "release", StringComparison.OrdinalIgnoreCase))
        {
            return HandleReleaseAsync(cancellationToken);
        }

        return Task.CompletedTask;
    }

    private async Task HandlePressAsync(CancellationToken cancellationToken)
    {
        var isToggle = IsToggleMode();
        if (isToggle)
        {
            _isOn = !_isOn;
            PublishState(_isOn);
            Context.ReportStatus(_isOn ? "ON" : "OFF");

            var raw = _isOn
                ? GetString("payload", "toggle")
                : GetString("offPayload", "false");
            var msg = BuildCommandMessage(raw);
            await EmitAsync("press", msg, cancellationToken);
            return;
        }

        _isOn = true;
        PublishState(true);
        Context.ReportStatus("pressed");

        var pressMsg = BuildCommandMessage(GetString("payload", "toggle"));
        await EmitAsync("press", pressMsg, cancellationToken);
    }

    private async Task HandleReleaseAsync(CancellationToken cancellationToken)
    {
        if (IsToggleMode())
            return;

        _isOn = false;
        PublishState(false);
        Context.ReportStatus("released");

        var releaseMsg = BuildCommandMessage(GetString("offPayload", "false"));
        await EmitAsync("release", releaseMsg, cancellationToken);
    }

    private FlowMessage BuildCommandMessage(string raw)
    {
        var rawTag = GetString("tag", "").Trim();
        var rawField = GetString("field", "").Trim();
        var effectiveTag = string.IsNullOrEmpty(rawTag) ? $"button/{Context.NodeId}" : rawTag;
        var effectiveField = string.IsNullOrEmpty(rawField) ? StandardTagFields.Val : rawField;
        var fieldVal = ParseFieldValue(raw);

        var frame = TagFrame.Single(
            effectiveTag,
            effectiveField,
            fieldVal,
            TagIntent.Command,
            unchecked(++_seq));
        return FlowMessage.FromFrame(frame, Context.NodeId);
    }

    private static TagFieldValue ParseFieldValue(string raw)
    {
        var trimmed = raw.Trim();
        if (string.Equals(trimmed, "toggle", StringComparison.OrdinalIgnoreCase))
            return TagFieldValue.Trigger("toggle");
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
            return TagFieldValue.FromBool(true);
        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
            return TagFieldValue.FromBool(false);
        if (double.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
            && double.IsFinite(number))
            return TagFieldValue.FromNumber(number);

        return TagFieldValue.FromText(raw);
    }

    private bool IsToggleMode()
        => string.Equals(GetString("mode", "momentary"), "toggle", StringComparison.OrdinalIgnoreCase);

    private void PublishState(bool active)
    {
        var label = GetString("buttonLabel", "Press");
        var tag = GetString("tag", "").Trim();
        PublishWidgetState(new { active, label, tag });
    }
}
