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
        Description = "Composes widget nodes into an editable CSS Grid floating overlay with cell merging and per-widget view variants.",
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
                Description = "Additional widget node IDs combined with square UI wire connections.",
            },
            new ParameterDefinition
            {
                Key = "gridCols",
                Label = "Grid Columns",
                Kind = ParameterKind.Number,
                DefaultValue = 4,
                Inline = false,
            },
            new ParameterDefinition
            {
                Key = "gridRows",
                Label = "Grid Rows",
                Kind = ParameterKind.Number,
                DefaultValue = 3,
                Inline = false,
            },
            new ParameterDefinition
            {
                Key = "gridLayout",
                Label = "Grid Cells (JSON)",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Inline = false,
                Description = "Cell positions, spans, and per-widget views edited directly inside the overlay window.",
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
        var gridCols = Math.Clamp((int)Math.Round(GetNumber("gridCols", 4)), 1, 12);
        var gridRows = Math.Clamp((int)Math.Round(GetNumber("gridRows", 3)), 1, 12);
        var gridLayout = GetString("gridLayout", "");
        var topMost = GetBool("topMost", true);
        var autoPopup = GetBool("autoPopup", false);

        PublishWidgetState(new
        {
            widgetNodeIds = ids,
            gridCols,
            gridRows,
            gridLayout,
            topMost,
            autoPopup,
            openRequestSeq = Volatile.Read(ref _openRequestSeq),
        });

        Context.ReportStatus($"{gridCols}x{gridRows}");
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
}
