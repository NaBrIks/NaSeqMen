// SPDX-License-Identifier: MIT
using NaSeqMen.Core.Nodes;

namespace NaSeqMen.Nodes.Basic;

internal sealed class CommentNode : NodeBase
{
    public override NodeTypeDescriptor Descriptor { get; } = new()
    {
        TypeId = "basic.comment",
        DisplayName = "Comment",
        Category = "Documentation",
        Description = "Displays Markdown on the canvas.",
        Color = "#4b5563",
        EditorOnly = true,
        WidgetKind = "markdown",
        Parameters =
        [
            new() { Key = "markdown", Label = "Markdown", Kind = ParameterKind.Multiline, DefaultValue = "" }
        ]
    };
}
