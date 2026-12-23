// SPDX-License-Identifier: MIT
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;

namespace NaSeqMen.Nodes.Antigravity;

internal sealed class ChatPanelMonitorNode : NodeBase
{
    private static readonly string[] DefaultSources = ["codex", "antigravity"];

    private static bool IsValidSourceId(string? value)
        => !string.IsNullOrWhiteSpace(value) &&
           value.Trim() is { Length: >= 1 and <= 16 } trimmed &&
           trimmed.All(ch => !char.IsControl(ch) && !char.IsWhiteSpace(ch));

    private readonly object _sync = new();
    private ChatRow[] _allRows = [];
    private string[] _onlineSources = [];
    private string _filter = "all";
    private bool _expanded;
    private string? _lastStatus;

    public override bool SupportsHotReload => true;

    public override NodeTypeDescriptor Descriptor { get; } = new()
    {
        TypeId = "desktop.chat-panel",
        DisplayName = "Chat Panel Monitor",
        Category = "Notifications",
        Description = "Virtual panel monitor widget on the canvas showing live chat statuses, filters, and click-to-open for testing alongside the hardware deck.",
        Color = "#2f6b7c",
        SupportsManualTrigger = true,
        WidgetKind = "chat-panel",
        Inputs =
        [
            new() { Id = "notifications", Label = "Notifications", Direction = PortDirection.Input, DataType = PortDataType.Object },
            new() { Id = "sources", Label = "Online sources", Direction = PortDirection.Input, DataType = PortDataType.Object },
        ],
        Outputs =
        [
            new() { Id = "open", Label = "Open", Direction = PortDirection.Output, DataType = PortDataType.String },
            new() { Id = "snapshot", Label = "Refresh", Direction = PortDirection.Output, DataType = PortDataType.Event },
        ],
        Parameters =
        [
            new()
            {
                Key = "hideWorkingFromList",
                Label = "Hide working from list (legacy mode)",
                Kind = ParameterKind.Boolean,
                DefaultValue = false,
                Inline = true,
                Description = "When enabled, mirrors legacy firmware behavior by showing working chats only in header counters instead of the list.",
            },
            new()
            {
                Key = "maxRows",
                Label = "Max Visible Rows",
                Kind = ParameterKind.Number,
                DefaultValue = 25,
                Inline = false,
                Description = "Maximum number of rows rendered in the monitor widget.",
            },
        ],
    };

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _allRows = [];
            _onlineSources = [];
            _filter = "all";
        }
        _lastStatus = null;
        PublishStateLockedSnapshot();
        return Task.CompletedTask;
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _allRows = [];
            _onlineSources = [];
            _filter = "all";
        }
        _lastStatus = null;
        return Task.CompletedTask;
    }

    public override Task OnParametersUpdatedAsync(CancellationToken cancellationToken)
    {
        PublishStateLockedSnapshot();
        return Task.CompletedTask;
    }

    public override Task OnManualTriggerAsync(FlowMessage? message, CancellationToken cancellationToken)
        => EmitAsync("snapshot", (message ?? new FlowMessage()).WithPayload("refresh"), cancellationToken);

    public override Task OnInputAsync(string port, FlowMessage message, CancellationToken cancellationToken)
    {
        if (port == "notifications")
        {
            var rows = ParseRows(message.Payload);
            var propOnline = ParseOnlineSourcesProperty(message.Properties);

            lock (_sync)
            {
                _allRows = rows;
                if (propOnline is not null)
                    _onlineSources = propOnline;
                EnsureFilterOnlineLocked();
            }

            PublishStateLockedSnapshot();
            return Task.CompletedTask;
        }

        if (port == "sources")
        {
            var online = ParseOnlineSourcesPayload(message.Payload);
            lock (_sync)
            {
                _onlineSources = online;
                EnsureFilterOnlineLocked();
            }

            PublishStateLockedSnapshot();
            return Task.CompletedTask;
        }

        return Task.CompletedTask;
    }

    public override async Task OnInteractAsync(string action, JsonElement? data, CancellationToken cancellationToken)
    {
        if (action == "refresh")
        {
            await EmitAsync("snapshot", new FlowMessage { Topic = "refresh", Payload = "refresh" }, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (action == "toggleMode")
        {
            lock (_sync)
            {
                _expanded = !_expanded;
            }
            PublishStateLockedSnapshot();
            return;
        }

        if (action == "filter")
        {
            var source = data is { ValueKind: JsonValueKind.Object } obj &&
                         obj.TryGetProperty("source", out var prop) &&
                         prop.ValueKind == JsonValueKind.String
                ? prop.GetString() ?? "all"
                : "all";

            lock (_sync)
            {
                if (source == "all")
                {
                    _filter = "all";
                }
                else if (IsValidSourceId(source) &&
                         (_onlineSources.Contains(source, StringComparer.Ordinal) ||
                          _allRows.Any(r => r.Source == source)))
                {
                    _filter = _filter == source ? "all" : source;
                }
            }

            PublishStateLockedSnapshot();
            return;
        }

        if (action == "open")
        {
            var id = data is { ValueKind: JsonValueKind.Object } obj &&
                     obj.TryGetProperty("id", out var prop) &&
                     prop.ValueKind == JsonValueKind.String
                ? prop.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(id))
                return;

            var msg = new FlowMessage { Topic = "panel.open", Payload = id };
            await EmitAsync("open", msg, cancellationToken).ConfigureAwait(false);
        }
    }

    private void PublishStateLockedSnapshot()
    {
        var hideWorking = GetBool("hideWorkingFromList", false);
        var maxRows = Math.Clamp((int)GetNumber("maxRows", 25), 1, 100);

        ChatRow[] all;
        string[] onlineSources;
        string filter;
        bool expanded;
        lock (_sync)
        {
            all = _allRows;
            onlineSources = _onlineSources;
            filter = _filter;
            expanded = _expanded;
        }

        var effectiveOnline = onlineSources.Length > 0
            ? onlineSources
            : all.Select(r => r.Source).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();

        var scoped = filter == "all"
            ? all
            : all.Where(r => r.Source == filter).ToArray();

        var attention = scoped.Count(r => r.State == "attention");
        var working = scoped.Count(r => r.State == "working");
        var ready = scoped.Count(r => r.State == "ready");
        var read = scoped.Count(r => r.State == "read");

        var bySource = new Dictionary<string, object>(StringComparer.Ordinal);
        var discoveredSources = DefaultSources
            .Concat(effectiveOnline.Concat(all.Select(r => r.Source)).OrderBy(s => s, StringComparer.Ordinal))
            .Where(IsValidSourceId)
            .Distinct(StringComparer.Ordinal);
        foreach (var src in discoveredSources)
        {
            var srcRows = all.Where(r => r.Source == src).ToArray();
            bySource[src] = new
            {
                online = effectiveOnline.Contains(src, StringComparer.Ordinal),
                total = srcRows.Length,
                attention = srcRows.Count(r => r.State == "attention"),
                working = srcRows.Count(r => r.State == "working"),
                ready = srcRows.Count(r => r.State == "ready"),
            };
        }

        var visible = (hideWorking ? scoped.Where(r => r.State != "working") : scoped)
            .Take(maxRows)
            .Select(r => new
            {
                id = r.Id,
                title = r.Title,
                state = r.State,
                source = r.Source,
                model = r.Model,
                reasoningEffort = r.ReasoningEffort,
                context = r.Context,
                detail = r.Detail,
                priority = r.Priority,
            })
            .ToArray();

        PublishWidgetState(new
        {
            onlineSources = effectiveOnline,
            filter,
            expanded,
            hideWorkingFromList = hideWorking,
            counts = new
            {
                attention,
                working,
                ready,
                read,
                total = scoped.Length,
                visible = visible.Length,
                bySource,
            },
            rows = visible,
        });

        var status = $"desktop.panel_counts|!{attention} · ⟳{working} · ●{ready} / {scoped.Length}";
        if (Interlocked.Exchange(ref _lastStatus, status) != status)
            Context.ReportStatus(status);
    }

    private void EnsureFilterOnlineLocked()
    {
        if (_filter != "all" &&
            !_onlineSources.Contains(_filter, StringComparer.Ordinal) &&
            !_allRows.Any(r => r.Source == _filter))
        {
            _filter = "all";
        }
    }

    private static ChatRow[] ParseRows(object? payload)
    {
        try
        {
            var json = payload is JsonElement elem ? elem : JsonSerializer.SerializeToElement(payload, ChatRow.JsonOptions);
            if (json.ValueKind != JsonValueKind.Array)
                return [];

            var rows = json.Deserialize<ChatRow[]>(ChatRow.JsonOptions) ?? [];
            return rows.Where(r => r is not null && !string.IsNullOrEmpty(r.Id) && !string.IsNullOrEmpty(r.Title))
                .Select(r => r with
                {
                    Model = r.Model ?? "",
                    ReasoningEffort = r.ReasoningEffort ?? "",
                    Context = r.Context ?? "",
                    Detail = r.Detail ?? "",
                })
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string[]? ParseOnlineSourcesProperty(IDictionary<string, object?> props)
    {
        if (!props.TryGetValue("onlineSources", out var raw) || raw is null)
            return null;

        if (raw is string[] arr)
            return arr.Where(IsValidSourceId).Select(s => s.Trim()).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();

        if (raw is IEnumerable<string> seq)
            return seq.Where(IsValidSourceId).Select(s => s.Trim()).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();

        if (raw is JsonElement { ValueKind: JsonValueKind.Array } json)
            return json.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(IsValidSourceId).Select(s => s.Trim()).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();

        return null;
    }

    private static string[] ParseOnlineSourcesPayload(object? payload)
    {
        try
        {
            var json = payload is JsonElement elem ? elem : JsonSerializer.SerializeToElement(payload);
            if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("online", out var online))
                json = online;
            if (json.ValueKind != JsonValueKind.Array)
                return [];

            return json.EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()!)
                .Where(IsValidSourceId)
                .Select(s => s.Trim())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
