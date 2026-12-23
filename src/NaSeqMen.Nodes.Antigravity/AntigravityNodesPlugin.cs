// SPDX-License-Identifier: MIT
using System.Text.Json;
using NaSeqMen.Core.Nodes;

namespace NaSeqMen.Nodes.Antigravity;

public sealed class AntigravityNodesPlugin : INodePlugin
{
    public string PluginId => "naseqmen.antigravity";
    public string DisplayName => "Google Antigravity";

    public IEnumerable<Func<INode>> GetNodeFactories()
    {
        yield return () => new AntigravityChatsNode();
        yield return () => new ExternalChatAgentNode();
        yield return () => new ChatInboxNode();
        yield return () => new ChatPanelMonitorNode();
    }

    public Task<object?> HandleActionAsync(string action, JsonElement? data, CancellationToken cancellationToken)
    {
        if (action != "snapshot")
            return Task.FromResult<object?>(new { ok = false, error = "antigravity.unknown_action" });
        return Task.Run<object?>(() =>
        {
            try
            {
                return new { ok = true, notifications = AntigravityChatsNode.Project(AntigravityDesktopSource.Read(cancellationToken)) };
            }
            catch (Exception exception) when (AntigravityChatsNode.IsSourceError(exception))
            {
                return new { ok = false, error = "antigravity.source_unavailable", detail = exception.Message };
            }
        }, cancellationToken);
    }
}
