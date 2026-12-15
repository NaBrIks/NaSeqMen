// SPDX-License-Identifier: MIT
using System.Text.Json;
using NaSeqMen.Core.Nodes;

namespace NaSeqMen.Nodes.Codex;

public sealed class CodexNodesPlugin : INodePlugin
{
    private readonly CodexInbox _inbox = CodexInbox.ForWorkspace();
    public string PluginId => "naseqmen.codex";

    public string DisplayName => "Codex Desktop";

    public IEnumerable<Func<INode>> GetNodeFactories()
    {
        yield return () => new CodexChatsNode(_inbox, CodexDesktopWindow.ProbePresence);
    }

    public Task<object?> HandleActionAsync(string action, JsonElement? data, CancellationToken cancellationToken)
    {
        if (action != "snapshot")
            return Task.FromResult<object?>(new { ok = false, error = "codex.unknown_action" });

        return Task.Run<object?>(() =>
        {
            try
            {
                var rows = _inbox.Snapshot(null, cancellationToken);
                return new
                {
                    ok = true,
                    source = "codex-desktop-local",
                    notifications = rows.Select(row => new
                    {
                        id = row.Id, title = row.Title, state = row.State, turnId = row.TurnId,
                        model = row.Model, reasoningEffort = row.ReasoningEffort
                    }).ToArray()
                };
            }
            catch (Exception error) when (CodexChatsNode.IsSourceError(error))
            {
                return new { ok = false, error = "codex.source_unavailable", detail = error.Message };
            }
        }, cancellationToken);
    }
}
