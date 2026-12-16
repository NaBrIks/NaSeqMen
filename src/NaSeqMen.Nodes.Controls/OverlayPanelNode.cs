using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;

namespace NaSeqMen.Nodes.Controls;

public sealed class OverlayPanelNode : NodeBase
{
    public static readonly NodeTypeDescriptor TypeDescriptor = new()
    {
        TypeId = "controls.overlay-panel",
        DisplayName = "Overlay Panel",
        Category = "Controls",
        Color = "#0284c7",
        Description = "Composes one or more widget nodes into a reusable responsive UI panel that can float in an Always-on-Top window or open by URI.",
        WidgetKind = "overlay-panel",
        SupportsManualTrigger = true,
        Inputs =
        [
            new PortDefinition
            {
                Id = "widgets",
                Label = "Widgets",
                Direction = PortDirection.Input,
                DataType = PortDataType.Ui,
                Description = "Connect square UI outputs from widget nodes to compose them into this panel.",
            },
            new PortDefinition
            {
                Id = "open",
                Label = "Open Window",
                Direction = PortDirection.Input,
                DataType = PortDataType.Any,
                Description = "Any incoming message opens or focuses this overlay window.",
            },
        ],
        Outputs = [],
        Parameters =
        [
            new ParameterDefinition
            {
                Key = "widgetNodeIds",
                Label = "Widgets",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Inline = false,
                Placeholder = "node-id-1, node-id-2",
                Description = "Comma-separated widget node IDs combined into this panel.",
            },
            new ParameterDefinition
            {
                Key = "layout",
                Label = "Layout",
                Kind = ParameterKind.Select,
                DefaultValue = "column",
                Inline = true,
                Options =
                [
                    new ParameterOption("column", "Column"),
                    new ParameterOption("row", "Row"),
                    new ParameterOption("grid", "Grid"),
                ],
            },
            new ParameterDefinition
            {
                Key = "view",
                Label = "View Variant",
                Kind = ParameterKind.Select,
                DefaultValue = "auto",
                Inline = true,
                Options =
                [
                    new ParameterOption("auto", "Auto"),
                    new ParameterOption("compact", "Compact"),
                    new ParameterOption("expanded", "Expanded"),
                ],
            },
            new ParameterDefinition
            {
                Key = "topMost",
                Label = "Always on Top",
                Kind = ParameterKind.Boolean,
                DefaultValue = true,
                Inline = true,
            },
            new ParameterDefinition
            {
                Key = "autoPopup",
                Label = "Auto-popup on Ready",
                Kind = ParameterKind.Boolean,
                DefaultValue = false,
                Inline = false,
            },
        ],
    };

    private long _openRequestSeq;

    public override NodeTypeDescriptor Descriptor => TypeDescriptor;
    public override bool SupportsHotReload => true;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        PublishCurrentState();
        return Task.CompletedTask;
    }

    public override Task OnParametersUpdatedAsync(CancellationToken cancellationToken)
    {
        PublishCurrentState();
        return Task.CompletedTask;
    }

    public override Task OnInputAsync(string inputPortId, FlowMessage message, CancellationToken cancellationToken)
    {
        if (string.Equals(inputPortId, "open", StringComparison.Ordinal))
            RequestOpen();
        return Task.CompletedTask;
    }

    public override Task OnManualTriggerAsync(FlowMessage? message, CancellationToken cancellationToken)
    {
        RequestOpen();
        return Task.CompletedTask;
    }

    public override Task OnInteractAsync(string action, JsonElement? data, CancellationToken cancellationToken)
    {
        if (string.Equals(action, "open", StringComparison.OrdinalIgnoreCase))
            RequestOpen();
        return Task.CompletedTask;
    }

    private void RequestOpen()
    {
        Interlocked.Increment(ref _openRequestSeq);
        PublishCurrentState();
    }

    private void PublishCurrentState()
    {
        var ids = ParseWidgetIds(GetString("widgetNodeIds"));
        var layout = NormalizeLayout(GetString("layout", "column"));
        var view = NormalizeView(GetString("view", "auto"));
        var topMost = GetBool("topMost", true);
        var autoPopup = GetBool("autoPopup", false);

        PublishWidgetState(new
        {
            widgetNodeIds = ids,
            layout,
            view,
            topMost,
            autoPopup,
            openRequestSeq = Volatile.Read(ref _openRequestSeq),
        });

        Context.ReportStatus(ids.Length == 0
            ? "empty"
            : $"{ids.Length} widget{(ids.Length == 1 ? "" : "s")} · {layout}");
    }

    public static string[] ParseWidgetIds(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        return raw
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static string NormalizeLayout(string? value)
    {
        var v = (value ?? "").Trim().ToLowerInvariant();
        return v is "row" or "grid" ? v : "column";
    }

    private static string NormalizeView(string? value)
    {
        var v = (value ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(v) || v == "auto")
            return "auto";
        var clean = new string(v.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').Take(48).ToArray());
        return string.IsNullOrEmpty(clean) ? "auto" : clean;
    }
}
