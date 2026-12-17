using System.Text.Json;
using NaSeqMen.Nodes.Obs;

namespace NaSeqMen.Tests;

internal static class ObsAndControlsTests
{
    public static IReadOnlyList<(string Name, Func<Task> Run)> GetTests() =>
    [
        ("1. End-to-end OBS v5 Tag Bus: catalog, initial sync, batch VU, tag-filtered slider/button & loop-free feedback", Test1_EndToEndObsAndControlsFlow),
        ("2. OBS v5 authentication failure reports auth failed state (4009)", Test2_ObsAuthFailure),
    ];

    private static async Task Test1_EndToEndObsAndControlsFlow()
    {
        await using var obsServer = new MockObsServer(password: "secret123");
        await using var engine = TestHarness.CreateEngine();

        var ws = TestHarness.Workspace(
            [
                TestHarness.Node("obs", "obs.studio",
                    ("enabled", true),
                    ("tagPrefix", "obs1"),
                    ("host", "127.0.0.1"),
                    ("port", obsServer.Port),
                    ("password", "secret123"),
                    ("subscribeMeters", true),
                    ("meterThrottleMs", 0)),
                TestHarness.Node("vu", "controls.vu-meter",
                    ("tag", "obs1/Mic_Aux"), ("field", ""), ("min", 0), ("max", 100), ("unit", "%")),
                TestHarness.Node("btnMute", "controls.button",
                    ("tag", "obs1/Mic_Aux"), ("field", "mute"), ("mode", "momentary"), ("payload", "toggle"), ("buttonLabel", "Mute Mic")),
                TestHarness.Node("btnScene", "controls.button",
                    ("tag", "obs1/scene"), ("field", "val"), ("mode", "momentary"), ("payload", "BRB"), ("buttonLabel", "BRB Scene")),
                TestHarness.Node("btnRec", "controls.button",
                    ("tag", "obs1/record"), ("field", "active"), ("mode", "momentary"), ("payload", "toggle")),
                TestHarness.Node("btnStream", "controls.button",
                    ("tag", "obs1/stream"), ("field", "active"), ("mode", "momentary"), ("payload", "toggle")),
                TestHarness.Node("slider", "controls.slider",
                    ("tag", "obs1/Mic_Aux"), ("field", "vol"), ("min", 0), ("max", 100), ("step", 1), ("defaultValue", 25), ("unit", "%")),
                TestHarness.Node("dbgVu", "basic.debug", ("label", "vu")),
            ],
            [
                TestHarness.Edge("obs", "tags", "vu", "in"),
                TestHarness.Edge("vu", "out", "dbgVu", "in"),
                TestHarness.Edge("btnMute", "press", "obs", "in"),
                TestHarness.Edge("btnScene", "press", "obs", "in"),
                TestHarness.Edge("btnRec", "press", "obs", "in"),
                TestHarness.Edge("btnStream", "press", "obs", "in"),
                TestHarness.Edge("slider", "value", "obs", "in"),
                TestHarness.Edge("obs", "tags", "slider", "set"),
                TestHarness.Edge("obs", "tags", "btnMute", "set"),
            ]);

        await engine.DeployAsync(ws);

        // 1. Wait for OBS connection, tagCatalog population & initial volume sync (-12 dB -> 80%)
        await TestHarness.WaitUntilAsync(() =>
        {
            var w = TestHarness.GetWidgetJson(engine, "obs");
            var s = TestHarness.GetWidgetJson(engine, "slider");
            var v = TestHarness.GetWidgetJson(engine, "vu");
            return w.HasValue &&
                   w.Value.GetProperty("connected").GetBoolean() &&
                   w.Value.GetProperty("tagCatalog").GetArrayLength() >= 4 &&
                   s.HasValue &&
                   Math.Abs(s.Value.GetProperty("value").GetDouble() - 80.0) < 0.2 &&
                   v.HasValue &&
                   v.Value.GetProperty("setpoint").ValueKind == JsonValueKind.Number;
        }, timeoutMs: 5000, failMessage: "OBS node did not connect, populate tagCatalog, and sync initial Mic/Aux volume (-12 dB -> 80%).");

        Assert.True((obsServer.LastEventSubscriptions & ObsWebSocketClient.EventSubscriptionInputVolumeMeters) != 0,
            $"Expected InputVolumeMeters bit (65536) in eventSubscriptions, got {obsServer.LastEventSubscriptions}.");

        var obsWidget = TestHarness.GetWidgetJson(engine, "obs")!.Value;
        Assert.Equal("30.2.0", obsWidget.GetProperty("obsVersion").GetString(), "obsVersion");
        var catalogTags = obsWidget.GetProperty("tagCatalog").EnumerateArray().Select(e => e.GetProperty("tag").GetString()).ToArray();
        Assert.True(catalogTags.Contains("obs1/Mic_Aux") && catalogTags.Contains("obs1/Desktop Audio"), "Expected obs1/Mic_Aux and obs1/Desktop Audio in tagCatalog");

        // Initial snapshot must also set VU setpoint marker cleanly
        var vuInit = TestHarness.GetWidgetJson(engine, "vu")!.Value;
        Assert.Close(80.0, vuInit.GetProperty("setpoint").GetDouble(), 0.2, "Initial VU setpoint synced from OBS");

        // 2. Push BATCH InputVolumeMeters (Desktop Audio first, Mic/Aux second) -> VU Meter filters to Mic/Aux with RMS+Peak+InPeak
        await obsServer.SendVolumeMetersBatchAsync(
            ("Desktop Audio", [[0.05, 0.05, 0.05], [0.05, 0.05, 0.05]]),
            ("Mic/Aux", [[0.25, 0.5, 0.7079], [0.125, 0.25, 0.35]]));

        await TestHarness.WaitUntilAsync(() =>
        {
            var w = TestHarness.GetWidgetJson(engine, "vu");
            return w.HasValue && w.Value.GetProperty("peak").GetDouble() > 50.0;
        }, failMessage: "VuMeterNode did not receive filtered Mic/Aux update from batch frame.");

        var vuWidget = TestHarness.GetWidgetJson(engine, "vu")!.Value;
        var channels = vuWidget.GetProperty("channels");
        Assert.Equal(2, channels.GetArrayLength(), "Stereo channel count");
        Assert.Close(80.0, channels[0].GetProperty("rms").GetDouble(), 0.3, "CH0 RMS (-12 dB -> 80%)");
        Assert.Close(90.0, channels[0].GetProperty("peak").GetDouble(), 0.3, "CH0 Peak (-6 dB -> 90%)");
        Assert.Close(80.0, channels[1].GetProperty("peak").GetDouble(), 0.3, "CH1 Peak (-12 dB -> 80%)");
        Assert.Close(-6.0, vuWidget.GetProperty("db").GetDouble(), 0.2, "VU max db");
        Assert.Equal("obs1/Mic_Aux", vuWidget.GetProperty("tag").GetString(), "VU tag");

        await TestHarness.WaitUntilAsync(() => engine.GetDebugHistory().Any(d => d.Label == "vu"),
            failMessage: "DebugNode did not receive pass-through 1-entry VU TagFrame.");

        // 3. VirtualButtonNode press -> ToggleInputMute for Mic/Aux
        await engine.InteractNodeAsync("btnMute", "press");
        await TestHarness.WaitUntilAsync(
            () => obsServer.GetRequests().Any(r => r.RequestType == "ToggleInputMute"),
            failMessage: "ToggleInputMute request was not received by Mock OBS.");
        var muteReq = obsServer.GetRequests().Last(r => r.RequestType == "ToggleInputMute");
        Assert.Equal("Mic/Aux", muteReq.RequestData!.Value.GetProperty("inputName").GetString(), "ToggleInputMute inputName");
        await engine.InteractNodeAsync("btnMute", "release");

        // 4. VirtualSliderNode change (value = 42) -> SetInputVolume for Mic/Aux
        await engine.InteractNodeAsync("slider", "change", TestHarness.ToJsonElement(new { value = 42 }));
        await TestHarness.WaitUntilAsync(
            () => obsServer.GetRequests().Any(r => r.RequestType == "SetInputVolume"),
            failMessage: "SetInputVolume request was not received by Mock OBS.");
        var volReq = obsServer.GetRequests().Last(r => r.RequestType == "SetInputVolume");
        Assert.Equal("Mic/Aux", volReq.RequestData!.Value.GetProperty("inputName").GetString(), "SetInputVolume inputName");
        Assert.Close(-34.8, volReq.RequestData!.Value.GetProperty("inputVolumeDb").GetDouble(), 0.2, "42% -> -34.8 dB");

        // 5. Tag commands for scene/record/stream
        await engine.InteractNodeAsync("btnScene", "press");
        await engine.InteractNodeAsync("btnRec", "press");
        await engine.InteractNodeAsync("btnStream", "press");
        await TestHarness.WaitUntilAsync(
            () => obsServer.GetRequests().Any(r => r.RequestType == "SetCurrentProgramScene") &&
                  obsServer.GetRequests().Any(r => r.RequestType == "ToggleRecord") &&
                  obsServer.GetRequests().Any(r => r.RequestType == "ToggleStream"),
            failMessage: "Expected SetCurrentProgramScene, ToggleRecord, and ToggleStream requests.");
        var sceneReq = obsServer.GetRequests().Last(r => r.RequestType == "SetCurrentProgramScene");
        Assert.Equal("BRB", sceneReq.RequestData!.Value.GetProperty("sceneName").GetString(), "sceneName");

        // 6. Tag-isolated slider & button feedback: Desktop Audio change MUST NOT touch Mic/Aux slider or button!
        await obsServer.SendVolumeChangedAsync("Desktop Audio", inputVolumeMul: 0.01, inputVolumeDb: -40.0);
        await obsServer.SendMuteChangedAsync("Desktop Audio", inputMuted: true);
        await Task.Delay(80);
        Assert.Close(42.0, TestHarness.GetWidgetJson(engine, "slider")!.Value.GetProperty("value").GetDouble(), 0.2,
            "Desktop Audio volume change must NOT move Mic/Aux slider");
        Assert.False(TestHarness.GetWidgetJson(engine, "btnMute")!.Value.GetProperty("active").GetBoolean(),
            "Desktop Audio mute change must NOT flip Mic/Aux mute button");

        // Now send Mic/Aux feedback -> slider & VU setpoint sync to 90% without re-emitting SetInputVolume
        var volCountBefore = obsServer.GetRequests().Count(r => r.RequestType == "SetInputVolume");
        await obsServer.SendVolumeChangedAsync("Mic/Aux", inputVolumeMul: 0.5, inputVolumeDb: -6.0);
        await obsServer.SendMuteChangedAsync("Mic/Aux", inputMuted: true);

        await TestHarness.WaitUntilAsync(() =>
        {
            var s = TestHarness.GetWidgetJson(engine, "slider");
            var b = TestHarness.GetWidgetJson(engine, "btnMute");
            var v = TestHarness.GetWidgetJson(engine, "vu");
            return s.HasValue && Math.Abs(s.Value.GetProperty("value").GetDouble() - 90.0) < 0.2 &&
                   b.HasValue && b.Value.GetProperty("active").GetBoolean() &&
                   v.HasValue && Math.Abs(v.Value.GetProperty("setpoint").GetDouble() - 90.0) < 0.2;
        }, failMessage: "Mic/Aux slider, mute button, and VU setpoint did not sync from OBS events.");

        await Task.Delay(120);
        var volCountAfter = obsServer.GetRequests().Count(r => r.RequestType == "SetInputVolume");
        Assert.Equal(volCountBefore, volCountAfter, "Feedback sync via slider.set must not re-emit SetInputVolume");
    }

    private static async Task Test2_ObsAuthFailure()
    {
        await using var obsServer = new MockObsServer(password: "secret123");
        await using var engine = TestHarness.CreateEngine();

        var ws = TestHarness.Workspace(
            [
                TestHarness.Node("obs", "obs.studio",
                    ("enabled", true),
                    ("host", "127.0.0.1"),
                    ("port", obsServer.Port),
                    ("password", "wrong-password"),
                    ("subscribeMeters", true)),
            ],
            []);

        await engine.DeployAsync(ws);

        await TestHarness.WaitUntilAsync(() =>
        {
            var statuses = engine.GetNodeStatuses();
            return obsServer.AuthFailureCount >= 1 &&
                   statuses.TryGetValue("obs", out var st) &&
                   string.Equals(st, "auth failed", StringComparison.OrdinalIgnoreCase);
        }, timeoutMs: 5000, failMessage: "Expected OBS node to report 'auth failed' on invalid password.");
    }
}
