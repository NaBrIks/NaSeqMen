using System.Text.Json;
using NaSeqMen.Core.Devices;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;

namespace NaSeqMen.Nodes.Interception;

/// <summary>
/// Multi-port hub representing the single Interception driver with all 10 keyboard and 10 mouse channels.
/// </summary>
public sealed class InterceptionHubNode : NodeBase
{
    private static readonly (string PortId, string FilterKey, string Kind)[] Channels = BuildChannels();

    private static (string PortId, string FilterKey, string Kind)[] BuildChannels()
    {
        var list = new List<(string, string, string)>(InterceptionConstants.MaxDevice);
        for (var i = 1; i <= InterceptionConstants.MaxKeyboard; i++)
            list.Add(($"kb{i}", $"kb{i}Filter", "keyboard"));
        for (var i = 1; i <= InterceptionConstants.MaxMouse; i++)
            list.Add(($"mouse{i}", $"mouse{i}Filter", "mouse"));
        return list.ToArray();
    }

    private static IReadOnlyList<PortDefinition> BuildOutputs()
    {
        var list = new List<PortDefinition>(1 + InterceptionConstants.MaxDevice)
        {
            new()
            {
                Id = "all",
                Label = "All Events",
                Direction = PortDirection.Output,
                DataType = PortDataType.Object,
                Description = "Universal monitor output receiving events from all active channels (and all connected devices when Monitor All is enabled).",
            },
        };
        for (var i = 1; i <= InterceptionConstants.MaxKeyboard; i++)
            list.Add(new PortDefinition { Id = $"kb{i}", Label = $"KB {i}", Direction = PortDirection.Output, DataType = PortDataType.Object });
        for (var i = 1; i <= InterceptionConstants.MaxMouse; i++)
            list.Add(new PortDefinition { Id = $"mouse{i}", Label = $"Mouse {i}", Direction = PortDirection.Output, DataType = PortDataType.Object });
        return list;
    }

    private static IReadOnlyList<ParameterDefinition> BuildParameters()
    {
        var list = new List<ParameterDefinition>
        {
            new()
            {
                Key = "active",
                Label = "Active",
                Kind = ParameterKind.Boolean,
                DefaultValue = false,
                Inline = true,
                Description = "Enable hardware hooks for configured hub channels.",
            },
            new()
            {
                Key = "monitorAll",
                Label = "Monitor All Devices",
                Kind = ParameterKind.Boolean,
                DefaultValue = false,
                Inline = true,
                Description = "Capture all connected keyboards and mice on the All Events port for device discovery and probing.",
            },
            new()
            {
                Key = "defaultAction",
                Label = "Default Action",
                Kind = ParameterKind.Select,
                DefaultValue = "pass",
                Inline = true,
                Options =
                [
                    new ParameterOption("pass", "Pass"),
                    new ParameterOption("suppress", "Suppress"),
                ],
            },
        };
        for (var i = 1; i <= InterceptionConstants.MaxKeyboard; i++)
            list.Add(CreateFilterParam($"kb{i}Filter", $"KB {i} Filter", "HWID substring, HWID#N, or slot 1-10"));
        for (var i = 1; i <= InterceptionConstants.MaxMouse; i++)
            list.Add(CreateFilterParam($"mouse{i}Filter", $"Mouse {i} Filter", "HWID substring, HWID#N, or slot 11-20"));

        list.Add(new ParameterDefinition
        {
            Key = "captureMove",
            Label = "Capture Mouse Move",
            Kind = ParameterKind.Boolean,
            DefaultValue = false,
            Inline = false,
        });
        list.Add(new ParameterDefinition
        {
            Key = "decisionTimeoutMs",
            Label = "Decision Timeout (ms)",
            Kind = ParameterKind.Number,
            DefaultValue = 60,
            Inline = false,
        });
        list.Add(new ParameterDefinition
        {
            Key = "dllPath",
            Label = "DLL Path",
            Kind = ParameterKind.String,
            DefaultValue = "",
            Placeholder = "Auto-detect interception.dll",
            Inline = false,
        });
        return list;
    }

    public static readonly NodeTypeDescriptor TypeDescriptor = new()
    {
        TypeId = "interception.hub",
        DisplayName = "Interception Hub",
        Category = "Interception",
        Color = "#991b1b",
        Description = "Full Interception driver hub supporting up to 10 keyboard channels and 10 mouse channels with dynamic per-device ports and a shared loop-back Return / Action input.",
        WidgetKind = "interception-device",
        Inputs =
        [
            new PortDefinition
            {
                Id = "return",
                Label = "Return / Action",
                Direction = PortDirection.Input,
                DataType = PortDataType.Object,
                Description = "Loop-back stroke decision or direct hardware injection port.",
            },
        ],
        Outputs = BuildOutputs(),
        Parameters = BuildParameters(),
    };

    private readonly List<IDisposable> _subscriptions = new();
    private readonly Dictionary<string, int> _boundSlots = new(StringComparer.Ordinal);
    private IDisposable? _deviceMonitorSub;
    private string _defaultAction = "pass";
    private string _dllPath = string.Empty;
    private int _configuredChannels;
    private bool _active;
    private bool _monitorAll;

    public override NodeTypeDescriptor Descriptor => TypeDescriptor;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _active = GetBool("active", false);
        _monitorAll = GetBool("monitorAll", false);
        _defaultAction = GetString("defaultAction", "pass");
        _dllPath = GetString("dllPath", "").Trim();
        var captureMove = GetBool("captureMove", false);
        var timeoutMs = (int)Math.Clamp(GetNumber("decisionTimeoutMs", 60), 5, 2000);

        InterceptionDriverService.Instance.StateChanged += OnServiceStateChanged;
        _boundSlots.Clear();
        _configuredChannels = 0;

        if (_active)
        {
            _deviceMonitorSub = Context.DeviceMonitor.Subscribe(
                DeviceChangeCategory.InputDevices,
                evt => InterceptionDriverService.Instance.HandleHotPlugEvent(
                    evt,
                    string.IsNullOrEmpty(_dllPath) ? null : _dllPath),
                TimeSpan.FromMilliseconds(600));

            foreach (var (portId, filterKey, kind) in Channels)
            {
                var rawFilter = GetString(filterKey, "").Trim();
                if (string.IsNullOrEmpty(rawFilter))
                    continue;

                _configuredChannels++;

                var (hwidFilter, instanceIndex, explicitSlot) = ParseChannelFilter(rawFilter);
                var cfg = new InterceptionSubscriptionConfig
                {
                    NodeId = Context.NodeId,
                    OutputPortId = portId,
                    DeviceKind = kind,
                    HardwareIdFilter = hwidFilter,
                    InstanceIndex = instanceIndex,
                    ExplicitSlot = explicitSlot,
                    CaptureMove = captureMove,
                    DefaultAction = _defaultAction,
                    DecisionTimeoutMs = timeoutMs,
                    DllPath = string.IsNullOrEmpty(_dllPath) ? null : _dllPath,
                };

                var capturedPort = portId;
                var mirrorToAll = !_monitorAll;
                var handle = InterceptionDriverService.Instance.Subscribe(
                    cfg,
                    msg => mirrorToAll
                        ? Task.WhenAll(EmitAsync(capturedPort, msg), EmitAsync("all", msg.Clone()))
                        : EmitAsync(capturedPort, msg),
                    out var slot,
                    out _);

                _subscriptions.Add(handle);
                if (slot > 0)
                    _boundSlots[portId] = slot;
            }

            if (_monitorAll)
            {
                var allCfg = new InterceptionSubscriptionConfig
                {
                    NodeId = Context.NodeId,
                    OutputPortId = "all",
                    DeviceKind = "any",
                    MatchAllDevices = true,
                    CaptureMove = captureMove,
                    DefaultAction = _defaultAction,
                    DecisionTimeoutMs = timeoutMs,
                    DllPath = string.IsNullOrEmpty(_dllPath) ? null : _dllPath,
                };

                var allHandle = InterceptionDriverService.Instance.Subscribe(
                    allCfg,
                    msg => EmitAsync("all", msg),
                    out _,
                    out _);

                _subscriptions.Add(allHandle);
            }
        }

        PublishState(refreshDevices: true);
        return Task.CompletedTask;
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        CleanupSubscriptions();
        return Task.CompletedTask;
    }

    public override Task OnInputAsync(string inputPortId, FlowMessage message, CancellationToken cancellationToken)
    {
        if (inputPortId == "return")
        {
            InterceptionDriverService.Instance.CompleteDecision(
                message,
                _defaultAction,
                string.IsNullOrEmpty(_dllPath) ? null : _dllPath);
        }

        return Task.CompletedTask;
    }

    public override Task OnInteractAsync(string action, JsonElement? data, CancellationToken cancellationToken)
    {
        switch (action)
        {
            case "refreshDevices":
                PublishState(refreshDevices: true);
                break;
            case "reconnect":
                InterceptionDriverService.Instance.Reconnect(
                    string.IsNullOrEmpty(_dllPath) ? null : _dllPath,
                    recreateContext: true);
                PublishState(refreshDevices: false);
                break;
            case "panicRelease":
                InterceptionDriverService.Instance.EmergencyReleaseAllFilters();
                PublishState(refreshDevices: false);
                break;
            case "resetPanic":
                InterceptionDriverService.Instance.ResetPanic();
                PublishState(refreshDevices: false);
                break;
        }

        return Task.CompletedTask;
    }

    private void OnServiceStateChanged() => PublishState(refreshDevices: false);

    private void PublishState(bool refreshDevices)
    {
        var snapshot = InterceptionDriverService.Instance.GetSnapshot(
            string.IsNullOrEmpty(_dllPath) ? null : _dllPath,
            refreshDevices);

        _boundSlots.Clear();
        if (_active)
        {
            foreach (var kv in InterceptionDriverService.Instance.GetBoundSlotsForNode(Context.NodeId))
                _boundSlots[kv.Key] = kv.Value;
        }

        var status = snapshot.PanicTriggered
            ? "PANIC: released"
            : !_active
                ? "inactive"
                : !snapshot.DriverAvailable
                    ? "driver unavailable"
                    : _monitorAll
                        ? $"hooked: ALL ({_boundSlots.Count} ch)"
                        : _configuredChannels > 0 && _boundSlots.Count == 0
                            ? "waiting for device"
                            : $"hooked: {_boundSlots.Count} ch";

        Context.ReportStatus(status);
        PublishWidgetState(new
        {
            mode = "hub",
            active = _active,
            monitorAll = _monitorAll,
            driverAvailable = snapshot.DriverAvailable,
            loadedLibraryPath = snapshot.LoadedLibraryPath,
            lastError = snapshot.LastError,
            panicTriggered = snapshot.PanicTriggered,
            configuredChannels = _configuredChannels,
            boundSlots = _boundSlots,
            devices = snapshot.Devices,
        });
    }

    private void CleanupSubscriptions()
    {
        InterceptionDriverService.Instance.StateChanged -= OnServiceStateChanged;
        _deviceMonitorSub?.Dispose();
        _deviceMonitorSub = null;
        foreach (var sub in _subscriptions)
            sub.Dispose();
        _subscriptions.Clear();
        _boundSlots.Clear();
    }

    public override ValueTask DisposeAsync()
    {
        CleanupSubscriptions();
        return ValueTask.CompletedTask;
    }

    private static (string HwidFilter, int InstanceIndex, int ExplicitSlot) ParseChannelFilter(string raw)
    {
        if (int.TryParse(raw, out var slot) && slot is >= 1 and <= InterceptionConstants.MaxDevice)
            return (string.Empty, 1, slot);

        var hashIdx = raw.LastIndexOf('#');
        if (hashIdx > 0 && hashIdx < raw.Length - 1 &&
            int.TryParse(raw[(hashIdx + 1)..], out var instance) && instance >= 1)
        {
            return (raw[..hashIdx].Trim(), instance, 0);
        }

        return (raw, 1, 0);
    }

    private static ParameterDefinition CreateFilterParam(string key, string label, string placeholder)
        => new()
        {
            Key = key,
            Label = label,
            Kind = ParameterKind.String,
            DefaultValue = "",
            Placeholder = placeholder,
            Inline = false,
        };
}
