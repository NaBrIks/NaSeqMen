using NaSeqMen.Core.Devices;
using NaSeqMen.Engine.Devices;
using NaSeqMen.Nodes.Interception;

namespace NaSeqMen.Tests;

internal static class DeviceHotPlugTests
{
    public static IReadOnlyList<(string Name, Func<Task> Run)> GetTests() =>
    [
        ("1. DeviceChangeHub category filtering & debounce coalescing", Test1_HubFilteringAndDebounce),
        ("2. Interception auto-reconnects slot on HID hot-plug without redeploy", Test2_InterceptionAutoReconnectOnHotPlug),
        ("3. Interception manual reconnect action rebinds moved slot", Test3_InterceptionManualReconnect),
    ];

    private static async Task RunIsolatedAsync(Func<MockInterceptionBackend, Task> body)
    {
        using var mock = new MockInterceptionBackend();
        InterceptionDriverService.Instance.SetBackendForTesting(mock);
        try
        {
            await body(mock);
        }
        finally
        {
            InterceptionDriverService.Instance.ResetPanic();
            InterceptionDriverService.Instance.SetBackendForTesting(null);
        }
    }

    private static async Task Test1_HubFilteringAndDebounce()
    {
        using var hub = new DeviceChangeHub();
        var inputEvents = new List<DeviceChangeEvent>();
        var serialEvents = new List<DeviceChangeEvent>();
        var sync = new object();

        using var inputSub = hub.Subscribe(
            DeviceChangeCategory.InputDevices,
            evt => { lock (sync) inputEvents.Add(evt); },
            debounce: TimeSpan.FromMilliseconds(50));

        using var serialSub = hub.Subscribe(
            DeviceChangeCategory.SerialPort,
            evt => { lock (sync) serialEvents.Add(evt); });

        // Unrelated category must not trigger InputDevices subscriber
        hub.Publish(new DeviceChangeEvent(DeviceChangeCategory.SerialPort, DeviceChangeKind.Arrived, @"COM3", DateTimeOffset.UtcNow));

        await TestHarness.WaitUntilAsync(() =>
        {
            lock (sync) return serialEvents.Count == 1;
        }, failMessage: "Expected SerialPort subscriber to receive COM3 event.");

        await Task.Delay(120);
        lock (sync)
            Assert.Equal(0, inputEvents.Count, "InputDevices subscriber should ignore SerialPort event");

        // Burst of 5 HID/Keyboard events within debounce window should coalesce into 1 callback
        for (var i = 0; i < 5; i++)
        {
            hub.Publish(new DeviceChangeEvent(DeviceChangeCategory.Hid, DeviceChangeKind.Arrived, $@"HID\DEV_{i}", DateTimeOffset.UtcNow));
        }

        await TestHarness.WaitUntilAsync(() =>
        {
            lock (sync) return inputEvents.Count == 1;
        }, timeoutMs: 1500, failMessage: "Expected debounced InputDevices event.");

        await Task.Delay(120);
        lock (sync)
        {
            Assert.Equal(1, inputEvents.Count, "debounced burst count");
            Assert.Contains("HID\\DEV_4", inputEvents[0].DevicePath ?? string.Empty, "last event in burst kept");
        }
    }

    private static Task Test2_InterceptionAutoReconnectOnHotPlug() => RunIsolatedAsync(async mock =>
    {
        const string kbHwid = @"HID\VID_CAFE&PID_1001&MI_00";
        mock.SetHardwareId(2, kbHwid);

        using var hub = new DeviceChangeHub();
        await using var engine = TestHarness.CreateEngine(hub);

        var ws = TestHarness.Workspace(
            [
                TestHarness.Node("hub", "interception.hub",
                    ("active", true),
                    ("kb1Filter", "VID_CAFE&PID_1001")),
            ],
            []);

        await engine.DeployAsync(ws);
        await TestHarness.WaitUntilAsync(
            () => mock.GetSlotFilter(2) == InterceptionConstants.FilterKeyAll,
            failMessage: "Expected initial filter on slot 2.");

        // Simulate USB unplug + replug onto slot 5
        mock.SetHardwareId(2, string.Empty);
        mock.SetHardwareId(5, kbHwid);

        // Non-input event must not move the slot yet
        hub.Publish(new DeviceChangeEvent(DeviceChangeCategory.Audio, DeviceChangeKind.Arrived, @"AUDIO\1", DateTimeOffset.UtcNow));
        await Task.Delay(150);
        Assert.Equal(InterceptionConstants.FilterKeyAll, mock.GetSlotFilter(2), "unrelated Audio event must not rebind");

        // Now publish HID arrival (debounced inside InterceptionHubNode for 600ms)
        hub.Publish(new DeviceChangeEvent(DeviceChangeCategory.Hid, DeviceChangeKind.Arrived, kbHwid, DateTimeOffset.UtcNow));

        await TestHarness.WaitUntilAsync(
            () => mock.GetSlotFilter(5) == InterceptionConstants.FilterKeyAll &&
                  mock.GetSlotFilter(2) == 0,
            timeoutMs: 3000,
            failMessage: "Expected Interception Hub to auto-reconnect filter from slot 2 to slot 5 without redeploy.");

        var widget = TestHarness.GetWidgetJson(engine, "hub");
        Assert.True(widget.HasValue, "hub widget state missing after hot-plug");
        Assert.Equal(5, widget!.Value.GetProperty("boundSlots").GetProperty("kb1").GetInt32(), "hub widget boundSlots.kb1");
    });

    private static Task Test3_InterceptionManualReconnect() => RunIsolatedAsync(async mock =>
    {
        const string kbHwid = @"HID\VID_BEEF&PID_2002&MI_00";
        mock.SetHardwareId(2, kbHwid);

        await using var engine = TestHarness.CreateEngine();
        var ws = TestHarness.Workspace(
            [
                TestHarness.Node("dev", "interception.device",
                    ("active", true),
                    ("deviceKind", "keyboard"),
                    ("hardwareIdFilter", "VID_BEEF&PID_2002")),
            ],
            []);

        await engine.DeployAsync(ws);
        await TestHarness.WaitUntilAsync(
            () => mock.GetSlotFilter(2) == InterceptionConstants.FilterKeyAll,
            failMessage: "Expected initial filter on slot 2.");

        // Device disappears from slot 2 -> manual reconnect puts node in waiting state
        mock.SetHardwareId(2, string.Empty);
        var ok1 = await engine.InteractNodeAsync("dev", "reconnect");
        Assert.True(ok1, "reconnect interact call failed");

        await TestHarness.WaitUntilAsync(
            () => mock.GetSlotFilter(2) == 0,
            failMessage: "Expected slot 2 filter to clear when device is unplugged.");

        var waitingWidget = TestHarness.GetWidgetJson(engine, "dev");
        Assert.True(waitingWidget.HasValue, "waiting widget state missing");
        Assert.Equal(0, waitingWidget!.Value.GetProperty("resolvedSlot").GetInt32(), "resolvedSlot when unplugged");

        // Device returns on slot 6 -> manual reconnect rebinds slot 6
        mock.SetHardwareId(6, kbHwid);
        var ok2 = await engine.InteractNodeAsync("dev", "reconnect");
        Assert.True(ok2, "second reconnect interact call failed");

        await TestHarness.WaitUntilAsync(
            () => mock.GetSlotFilter(6) == InterceptionConstants.FilterKeyAll,
            failMessage: "Expected slot 6 to be hooked after manual reconnect.");

        var boundWidget = TestHarness.GetWidgetJson(engine, "dev");
        Assert.True(boundWidget.HasValue, "bound widget state missing");
        Assert.Equal(6, boundWidget!.Value.GetProperty("resolvedSlot").GetInt32(), "resolvedSlot after manual reconnect");
    });
}
