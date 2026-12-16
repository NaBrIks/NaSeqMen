using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using NaSeqMen.Engine;

namespace NaSeqMen.Host;

[McpServerToolType]
internal sealed class NodeConfigTools
{
    [McpServerTool(Name = "get_node_config", ReadOnly = true),
     Description("Inspect a node's parameters, descriptor schema (defaults, base class), live status, and current widget state (including liveSamples and compileError).")]
    public static object GetNodeConfig(FlowEngine engine, NodeRegistry registry, string nodeId)
    {
        foreach (var flow in engine.CurrentWorkspace.Flows)
        {
            var inst = flow.Nodes.FirstOrDefault(n => n.Id == nodeId);
            if (inst is null) continue;

            registry.TryGetDescriptor(inst.TypeId, out var descriptor);
            var statuses = engine.GetNodeStatuses();
            var widgets = engine.GetWidgetStates();
            var running = engine.GetRunningNodeIds().Contains(nodeId, StringComparer.Ordinal);

            return new
            {
                found = true,
                flowId = flow.Id,
                flowName = flow.Name,
                inst.Id,
                inst.Title,
                inst.TypeId,
                inst.Enabled,
                running,
                status = statuses.GetValueOrDefault(nodeId),
                parameters = inst.Parameters,
                schema = descriptor?.Parameters.Select(p => new
                {
                    p.Key,
                    p.Label,
                    kind = p.Kind.ToString(),
                    p.DefaultValue,
                    p.Description,
                }),
                widgetState = widgets.GetValueOrDefault(nodeId),
            };
        }

        return new { found = false, error = "node_not_found", nodeId };
    }

    [McpServerTool(Name = "update_node_config"),
     Description("Hot-update one or more parameters on an existing node (e.g. rulesScript or code), save workspace, and apply in-place without restarting unrelated nodes.")]
    public static async Task<object> UpdateNodeConfig(
        FlowEngine engine,
        WorkspaceStore store,
        string nodeId,
        Dictionary<string, JsonElement?>? parameters = null,
        [Description("When true, clears stored overrides so all node parameters fall back to defaults before applying any patch.")]
        bool resetToDefaults = false,
        CancellationToken cancellationToken = default)
    {
        var result = await engine.UpdateNodeParametersAsync(nodeId, parameters, resetToDefaults, cancellationToken).ConfigureAwait(false);
        if (!result.Found)
            return new { ok = false, found = false, error = "node_not_found", nodeId };

        await store.SaveAsync(engine.CurrentWorkspace, cancellationToken).ConfigureAwait(false);
        return new
        {
            ok = true,
            result.Found,
            result.Running,
            result.HotReloaded,
            result.Status,
            result.WidgetState,
        };
    }

    [McpServerTool(Name = "trigger_node"),
     Description("Trigger manual execution on a running node (useful for refreshing snapshots or testing after hot-reloading rules).")]
    public static async Task<object> TriggerNode(
        FlowEngine engine,
        string nodeId,
        string? payload = null,
        CancellationToken cancellationToken = default)
    {
        var ok = await engine.TriggerNodeAsync(nodeId, payload, cancellationToken).ConfigureAwait(false);
        return new { ok, nodeId };
    }
}
