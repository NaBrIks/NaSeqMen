// SPDX-License-Identifier: MIT
extern alias AntigravityAsm;

using System.Formats.Cbor;
using System.Runtime.InteropServices;
using System.Text.Json;
using NaSeqMen.Core.Graph;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Engine;
using NaSeqMen.Nodes.Basic;
using NaSeqMen.Nodes.Codex;
using NaSeqMen.Nodes.Controls;
using NaSeqMen.Nodes.NaFlexDeck;
using AntigravityNode = AntigravityAsm::NaSeqMen.Nodes.Antigravity;

namespace NaSeqMen.Tests;

internal static class ChatScriptAndMonitorTests
{
    public static IReadOnlyList<(string Name, Func<Task> Run)> GetTests() =>
    [
        ("1. Antigravity IDLE with background activity (nfi=1) classifies ready/read + bg detail + workspace", TestAntigravityIdleBackgroundClassificationAsync),
        ("2. Codex DesktopUnread=false settles to read after 5s completion grace window + cwd/branch context", TestCodexReadSettlementAndContextAsync),
        ("3. Unity-style rulesScript hot-reload swaps rules in-place without restarting sibling nodes and preserves fallback on compile error", TestUnityRulesHotReloadAndFallbackAsync),
        ("4. ChatPanelMonitorNode tracks 4-state counts, source filters, hideWorkingFromList toggle, and open interaction", TestChatPanelMonitorNodeAsync),
        ("5. PanelProtocol capability-gates 8-key details CBOR vs 6-key legacy fallback", TestPanelProtocolDetailsCapabilityAsync),
        ("6. OverlayPanelNode supports hot-reload, parses widgetNodeIds, and emits openRequestSeq on open", TestOverlayPanelNodeAsync),
        ("7. Square PortDataType.Ui only matches Ui, attaches __ui to widgets, and carries no FlowMessage routes", TestSquareUiPortContractAsync),
        ("8. VuMeterNode setpoint port sets target marker without overwriting live level or emitting downstream", TestVuMeterSetpointPreservesLiveLevelAsync),
    ];

    private static async Task TestAntigravityIdleBackgroundClassificationAsync()
    {
        var dir = CreateTempDir();
        var receipts = Path.Combine(dir, "agy-read.json");
        try
        {
            var idReady = Guid.NewGuid();
            var idRead = Guid.NewGuid();
            var idWorking = Guid.NewGuid();

            Directory.CreateDirectory(Path.Combine(dir, "annotations"));
            // idReady updated at 200s, viewed at 100s -> ready + bg
            File.WriteAllText(Path.Combine(dir, "annotations", $"{idReady:D}.pbtxt"),
                "title:\"SCAN\" last_user_view_time:{seconds:100 nanos:0} plan_execute:true pinned:true");
            // idRead updated at 150s, viewed at 250s -> read + bg
            File.WriteAllText(Path.Combine(dir, "annotations", $"{idRead:D}.pbtxt"),
                "title:\"YASAK\" last_user_view_time:{seconds:250 nanos:0}");
            File.WriteAllText(Path.Combine(dir, "annotations", $"{idWorking:D}.pbtxt"),
                "title:\"Active\" last_user_view_time:{seconds:100 nanos:0}");

            ExecuteSqlite(Path.Combine(dir, "conversation_summaries.db"), $"""
                CREATE TABLE conversation_summaries (
                    conversation_id TEXT NOT NULL,
                    title TEXT NOT NULL,
                    status TEXT NOT NULL,
                    not_fully_idle INTEGER,
                    killed INTEGER,
                    last_modified_time TEXT NOT NULL,
                    step_count INTEGER,
                    workspace_uris TEXT,
                    parent_conversation_id TEXT,
                    nesting_depth INTEGER
                );
                INSERT INTO conversation_summaries VALUES
                    ('{idReady:D}', 'SCAN', 'CASCADE_RUN_STATUS_IDLE', 1, 0, '1970-01-01T00:03:20Z', 42, '["file:///c%3A/LocalProject/SCAN"]', '', 0),
                    ('{idRead:D}', 'YASAK', 'CASCADE_RUN_STATUS_IDLE', 1, 0, '1970-01-01T00:02:30Z', 19, '["file:///c%3A/GitKOE/YOLO_Helpers"]', '', 0),
                    ('{idWorking:D}', 'Active', 'CASCADE_RUN_STATUS_RUNNING', 1, 0, '1970-01-01T00:04:00Z', 5, '["file:///c%3A/GitKOE/esp32"]', '', 0);
                """);

            JsonElement emitted = default;
            var presence = new AntigravityAsm::NaSeqMen.Nodes.Conversations.DesktopAppPresence(true, 123, 456, null, dir);
            await using var node = new AntigravityNode.AntigravityChatsNode(
                () => presence,
                AntigravityNode.AntigravityDesktopSource.Read,
                receipts);
            await node.InitializeAsync(new NodeContext(
                "agy", "studio", "Antigravity",
                new Dictionary<string, JsonElement> { ["dataDirectory"] = JsonSerializer.SerializeToElement(dir) },
                (_, _, msg, _) =>
                {
                    emitted = (JsonElement)msg.Payload!;
                    return Task.CompletedTask;
                },
                _ => { }, (_, _) => { }), default);

            await node.OnInputAsync("read", new FlowMessage(), default);
            var rows = emitted.EnumerateArray().ToArray();
            Assert.Equal(3, rows.Length, "Expected 3 Antigravity rows");

            Assert.Equal("SCAN", rows[0].GetProperty("title").GetString());
            Assert.Equal("ready", rows[0].GetProperty("state").GetString(), "IDLE + nfi=1 must be ready when updated > viewed");
            Assert.Equal("SCAN", rows[0].GetProperty("context").GetString());
            Assert.Equal("", rows[0].GetProperty("reasoningEffort").GetString());
            Assert.True(rows[0].GetProperty("detail").GetString()!.Contains("bg", StringComparison.Ordinal), "Expected bg badge in detail");
            Assert.True(rows[0].GetProperty("detail").GetString()!.Contains("★", StringComparison.Ordinal), "Expected pinned star in detail");
            Assert.True(!rows[0].GetProperty("detail").GetString()!.Contains("#", StringComparison.Ordinal), "Internal step count must not appear in detail");

            Assert.Equal("Active", rows[1].GetProperty("title").GetString());
            Assert.Equal("working", rows[1].GetProperty("state").GetString());
            Assert.Equal("esp32", rows[1].GetProperty("context").GetString());

            Assert.Equal("YASAK", rows[2].GetProperty("title").GetString());
            Assert.Equal("read", rows[2].GetProperty("state").GetString(), "IDLE + nfi=1 must be read when viewed >= updated");
            Assert.Equal("YOLO_Helpers", rows[2].GetProperty("context").GetString());
            Assert.True(rows[2].GetProperty("detail").GetString()!.Contains("bg", StringComparison.Ordinal), "Expected bg detail for read chat with nfi=1");
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    private static async Task TestCodexReadSettlementAndContextAsync()
    {
        var dir = CreateTempDir();
        var receipts = Path.Combine(dir, "codex-read.json");
        try
        {
            var tSettled = Guid.NewGuid();
            var tFresh = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var oldDone = now.AddMinutes(-2).ToUnixTimeSeconds();
            var justDone = now.ToUnixTimeSeconds();

            ExecuteSqlite(Path.Combine(dir, "state_5.sqlite"), $"""
                CREATE TABLE threads (
                    id TEXT NOT NULL, title TEXT, updated_at INTEGER, cwd TEXT, git_branch TEXT,
                    model TEXT, reasoning_effort TEXT, tokens_used INTEGER, is_pinned INTEGER,
                    archived INTEGER, source TEXT, originator TEXT
                );
                INSERT INTO threads VALUES
                    ('{tSettled:D}', 'Old completed', {oldDone}, '\\\\?\\C:\\Proect\\Git.idea-box', 'master', 'gpt-5.4', 'high', 1000, 1, 0, 'vscode', 'Codex Desktop'),
                    ('{tFresh:D}', 'Just completed', {justDone}, 'C:\\GitKOE\\esp32', 'main', 'gpt-5.4', 'low', 500, 0, 0, 'vscode', 'Codex Desktop');
                """);
            ExecuteSqlite(Path.Combine(dir, "thread_history_1.sqlite"), $"""
                CREATE TABLE thread_turns (thread_id TEXT NOT NULL, turn_id TEXT NOT NULL, status TEXT NOT NULL, rollout_ordinal INTEGER, completed_at INTEGER);
                INSERT INTO thread_turns VALUES
                    ('{tSettled:D}', 'turn-old', 'completed', 1, {oldDone}),
                    ('{tFresh:D}', 'turn-new', 'completed', 1, {justDone});
                """);
            ExecuteSqlite(Path.Combine(dir, ".codex-global-state.sqlite"), """
                CREATE TABLE settings (scope TEXT NOT NULL, key TEXT NOT NULL, value TEXT NOT NULL);
                INSERT INTO settings VALUES ('global', 'electron-thread-read-state-v1', '{"unreadByIdentity":{"acc":{"local:1":[]}}}');
                """);

            // Seed prior receipt where turn-old was known as unread, turn-new just finished with a prior turn.
            File.WriteAllText(receipts, JsonSerializer.Serialize(new
            {
                Version = 1,
                Threads = new Dictionary<string, object>
                {
                    [tSettled.ToString("D")] = new { Id = "seed-same-turn", Working = false, Read = false, Opened = false, DesktopUnread = false },
                    [tFresh.ToString("D")] = new { Id = "prev-turn", Working = false, Read = true, Opened = true, DesktopUnread = false },
                }
            }));

            var inbox = new CodexInbox(receipts, static (d, ct) => CodexDesktopSource.Read(d, ct), static _ => { });
            var rows = inbox.Snapshot(null, dir, default);
            var settled = rows.Single(r => r.ThreadId == tSettled);
            var fresh = rows.Single(r => r.ThreadId == tFresh);

            Assert.Equal("read", settled.State, "Completed >5s ago with DesktopUnread=false must settle to read");
            Assert.Equal("Git.idea-box", settled.WorkspaceName);
            Assert.Equal("master", settled.GitBranch);
            Assert.True(settled.IsPinned, "Settled Codex row should preserve IsPinned");

            Assert.Equal("ready", fresh.State, "Fresh completion (<5s ago) stays ready until seen or grace elapses");
            Assert.Equal("esp32", fresh.WorkspaceName);
            Assert.Equal("main", fresh.GitBranch);
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    private sealed class CounterProbeNode : NodeBase
    {
        public int StartCount;
        public static readonly NodeTypeDescriptor Desc = new()
        {
            TypeId = "test.sibling",
            DisplayName = "Sibling",
            Category = "Basic",
        };
        public override NodeTypeDescriptor Descriptor => Desc;
        public override Task StartAsync(CancellationToken cancellationToken) { StartCount++; return Task.CompletedTask; }
    }

    private sealed class HotTestPlugin : INodePlugin
    {
        public readonly CounterProbeNode Sibling = new();
        public string PluginId => "test.hot";
        public string DisplayName => "Hot Test";
        public IEnumerable<Func<INode>> GetNodeFactories()
        {
            yield return () => Sibling;
        }
    }

    private static async Task TestUnityRulesHotReloadAndFallbackAsync()
    {
        var dir = CreateTempDir();
        try
        {
            var id1 = Guid.NewGuid();
            Directory.CreateDirectory(Path.Combine(dir, "annotations"));
            File.WriteAllText(Path.Combine(dir, "annotations", $"{id1:D}.pbtxt"),
                "title:\"HotChat\" last_user_view_time:{seconds:100 nanos:0}");
            ExecuteSqlite(Path.Combine(dir, "conversation_summaries.db"), $"""
                CREATE TABLE conversation_summaries (
                    conversation_id TEXT NOT NULL, title TEXT NOT NULL, status TEXT NOT NULL,
                    not_fully_idle INTEGER, killed INTEGER, last_modified_time TEXT NOT NULL,
                    step_count INTEGER, workspace_uris TEXT, parent_conversation_id TEXT, nesting_depth INTEGER
                );
                INSERT INTO conversation_summaries VALUES
                    ('{id1:D}', 'HotChat', 'CASCADE_RUN_STATUS_IDLE', 0, 0, '1970-01-01T00:05:00Z', 7, '["file:///c%3A/Repo/Demo"]', '', 0);
                """);

            var registry = new NodeRegistry();
            var hotPlugin = new HotTestPlugin();
            registry.RegisterPlugin(hotPlugin, "test");
            registry.RegisterPlugin(new AntigravityNode.AntigravityNodesPlugin(), "plugin");
            registry.RegisterPlugin(new BasicNodesPlugin(), "built-in");

            await using var engine = new FlowEngine(registry);
            var doc = new WorkspaceDocument
            {
                Flows =
                [
                    new FlowTab
                    {
                        Id = "f1",
                        Name = "Test",
                        Nodes =
                        [
                            new NodeInstance
                            {
                                Id = "agy",
                                TypeId = "antigravity.chats",
                                Parameters = new Dictionary<string, JsonElement>
                                {
                                    ["dataDirectory"] = JsonSerializer.SerializeToElement(dir),
                                    ["hideWhenOffline"] = JsonSerializer.SerializeToElement(false),
                                },
                            },
                            new NodeInstance { Id = "sib", TypeId = "test.sibling" },
                            new NodeInstance { Id = "dbg", TypeId = "basic.debug" },
                        ],
                        Edges =
                        [
                            new EdgeConnection { Id = "e1", FromNodeId = "agy", FromPortId = "notifications", ToNodeId = "dbg", ToPortId = "in" },
                        ],
                    }
                ],
            };

            await engine.DeployAsync(doc);
            Assert.Equal(1, hotPlugin.Sibling.StartCount, "Sibling starts once on initial deploy");

            // Hot-apply custom Unity-style derived class
            var customRule = """
                public class CustomAgyRule : AntigravityChatBehavior
                {
                    public override void Evaluate()
                    {
                        ChatState = "attention";
                        ContextText = "CUSTOM:" + Workspace;
                        DetailText = "steps=" + StepCount;
                    }
                }
                """;

            using var obs = engine.ObservePorts("agy", "notifications", isInput: false);
            var res1 = await engine.UpdateNodeParametersAsync("agy",
                new Dictionary<string, JsonElement?> { ["rulesScript"] = JsonSerializer.SerializeToElement(customRule) });

            Assert.True(res1.HotReloaded, "AntigravityChatsNode must support in-place hot-reload");
            Assert.Equal(1, hotPlugin.Sibling.StartCount, "Sibling node must NOT restart during hot-reload");

            var msg = await obs.Reader.ReadAsync();
            var json = (JsonElement)msg.Payload!;
            var row0 = json.EnumerateArray().First();
            Assert.Equal("attention", row0.GetProperty("state").GetString());
            Assert.Equal("CUSTOM:Demo", row0.GetProperty("context").GetString());
            Assert.Equal("steps=7", row0.GetProperty("detail").GetString());

            // Now apply an invalid script: compileError must be surfaced while node keeps running with previous valid script!
            var resBad = await engine.UpdateNodeParametersAsync("agy",
                new Dictionary<string, JsonElement?> { ["rulesScript"] = JsonSerializer.SerializeToElement("public class Broken : { ??? }") });
            Assert.True(resBad.HotReloaded, "HotReloaded should remain true on compile error");
            Assert.Equal("antigravity.rules_compile_error", resBad.Status);

            await engine.TriggerNodeAsync("agy");
            var msgAfterBad = await obs.Reader.ReadAsync();
            var rowAfterBad = ((JsonElement)msgAfterBad.Payload!).EnumerateArray().First();
            Assert.Equal("CUSTOM:Demo", rowAfterBad.GetProperty("context").GetString(), "Previous valid delegate remains active after compile error");
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    private static async Task TestChatPanelMonitorNodeAsync()
    {
        var registry = new NodeRegistry();
        registry.RegisterPlugin(new AntigravityNode.AntigravityNodesPlugin(), "plugin");
        await using var engine = new FlowEngine(registry);

        var inboxNode = registry.CreateNode("desktop.chat-inbox")!;
        var panelNode = registry.CreateNode("desktop.chat-panel")!;
        Assert.True(panelNode.SupportsHotReload, "ChatPanelMonitorNode should support hot-reload");

        var openEvents = new List<(string? Port, string Payload)>();
        await using var panel = panelNode;
        object? latestWidget = null;
        var ctx = new NodeContext(
            "mon", "f", "Monitor",
            new Dictionary<string, JsonElement> { ["hideWorkingFromList"] = JsonSerializer.SerializeToElement(false) },
            (_, port, msg, _) =>
            {
                openEvents.Add((port, msg.PayloadAsString()));
                return Task.CompletedTask;
            },
            _ => { },
            (_, _) => { },
            (_, w) => latestWidget = w);

        await panel.InitializeAsync(ctx, default);
        await panel.StartAsync(default);

        var rows = JsonSerializer.SerializeToElement(new[]
        {
            new { id = "r1", title = "Needs You", state = "attention", source = "codex", context = "esp32 · main", detail = "1m" },
            new { id = "r2", title = "Thinking", state = "working", source = "antigravity", context = "SCAN", detail = "#50 · now" },
            new { id = "r3", title = "Finished", state = "ready", source = "antigravity", context = "NaSeqMen", detail = "bg · 2m" },
        });
        var snapMsg = new FlowMessage { Payload = rows };
        snapMsg.Properties["onlineSources"] = new[] { "antigravity", "codex" };

        await panel.OnInputAsync("notifications", snapMsg, default);
        var stateJson = JsonSerializer.SerializeToElement(latestWidget);
        Assert.Equal(3, stateJson.GetProperty("rows").GetArrayLength(), "Working row must be visible by default");
        Assert.Equal(1, stateJson.GetProperty("counts").GetProperty("working").GetInt32());

        // Filter to codex only
        await panel.OnInteractAsync("filter", JsonSerializer.SerializeToElement(new { source = "codex" }), default);
        stateJson = JsonSerializer.SerializeToElement(latestWidget);
        Assert.Equal(1, stateJson.GetProperty("rows").GetArrayLength(), "Codex filter leaves 1 row");
        Assert.Equal("r1", stateJson.GetProperty("rows")[0].GetProperty("id").GetString());

        // Clear filter and enable legacy hideWorkingFromList
        await panel.OnInteractAsync("filter", JsonSerializer.SerializeToElement(new { source = "all" }), default);
        ctx.UpdateParameters(new Dictionary<string, JsonElement> { ["hideWorkingFromList"] = JsonSerializer.SerializeToElement(true) });
        await panel.OnParametersUpdatedAsync(default);
        stateJson = JsonSerializer.SerializeToElement(latestWidget);
        Assert.Equal(2, stateJson.GetProperty("rows").GetArrayLength(), "Legacy mode hides working row from list");
        Assert.Equal(1, stateJson.GetProperty("counts").GetProperty("working").GetInt32(), "Working count remains in summary");

        // Click open + refresh
        await panel.OnInteractAsync("open", JsonSerializer.SerializeToElement(new { id = "r1" }), default);
        await panel.OnInteractAsync("refresh", null, default);
        Assert.Equal(2, openEvents.Count);
        Assert.Equal("open", openEvents[0].Port);
        Assert.Equal("r1", openEvents[0].Payload);
        Assert.Equal("snapshot", openEvents[1].Port);
        _ = inboxNode;
    }

    private static Task TestPanelProtocolDetailsCapabilityAsync()
    {
        var chunk = new NotificationChunk(
            [new Notification("id-1", "Chat Title", "ready", "antigravity", "", "plan", "esp32 · main", "bg · #10 · 2m")],
            0);

        // 1. Legacy panel (no "details" channel): writes 6-key row map and promotes context into empty model
        var legacyState = new PanelState(1, true, "", "dev-1", "desk", 2, 1, ["studio", "desk"], ["notifications", "open", "trigger", "sources"], "dark");
        var legacyBytes = PanelProtocol.Command(PanelProtocol.Write, 10, legacyState, null, chunk);
        var legacyReader = new CborReader(legacyBytes, CborConformanceMode.Strict);
        legacyReader.ReadStartArray();
        legacyReader.ReadInt32(); legacyReader.ReadInt32();
        legacyReader.ReadStartMap();
        while (legacyReader.PeekState() != CborReaderState.EndMap)
        {
            var key = legacyReader.ReadTextString();
            if (key == "value")
            {
                legacyReader.ReadStartArray();
                Assert.Equal(6, legacyReader.ReadStartMap(), "Legacy row map must remain 6 keys");
                var rowDict = new Dictionary<string, string>();
                while (legacyReader.PeekState() != CborReaderState.EndMap)
                    rowDict[legacyReader.ReadTextString()] = legacyReader.ReadTextString();
                legacyReader.ReadEndMap();
                legacyReader.ReadEndArray();
                Assert.Equal("esp32 · main", rowDict["model"]);
                Assert.True(!rowDict.ContainsKey("context"), "Legacy mode must omit context key");
                break;
            }
            legacyReader.SkipValue();
        }

        // 2. Modern panel advertising "details" channel: writes 8-key row map including context and detail
        var modernState = legacyState with { Channels = ["notifications", "open", "trigger", "sources", "details"] };
        var modernBytes = PanelProtocol.Command(PanelProtocol.Write, 11, modernState, null, chunk);
        var modernReader = new CborReader(modernBytes, CborConformanceMode.Strict);
        modernReader.ReadStartArray();
        modernReader.ReadInt32(); modernReader.ReadInt32();
        modernReader.ReadStartMap();
        while (modernReader.PeekState() != CborReaderState.EndMap)
        {
            var key = modernReader.ReadTextString();
            if (key == "value")
            {
                modernReader.ReadStartArray();
                Assert.Equal(8, modernReader.ReadStartMap(), "Modern row map must include 8 keys when details channel is declared");
                var rowDict = new Dictionary<string, string>();
                while (modernReader.PeekState() != CborReaderState.EndMap)
                    rowDict[modernReader.ReadTextString()] = modernReader.ReadTextString();
                modernReader.ReadEndMap();
                modernReader.ReadEndArray();
                Assert.Equal("esp32 · main", rowDict["context"]);
                Assert.Equal("bg · #10 · 2m", rowDict["detail"]);
                break;
            }
            modernReader.SkipValue();
        }

        return Task.CompletedTask;
    }

    private static async Task TestOverlayPanelNodeAsync()
    {
        await using var panel = new OverlayPanelNode();
        Assert.Equal("overlay-panel", panel.Descriptor.WidgetKind);
        Assert.True(panel.SupportsHotReload, "OverlayPanelNode must support hot-reload");

        JsonElement lastWidget = default;
        var parameters = new Dictionary<string, JsonElement>
        {
            ["widgetNodeIds"] = JsonSerializer.SerializeToElement("vu-1, slider-1, vu-1"),
            ["gridCols"] = JsonSerializer.SerializeToElement(6),
            ["gridRows"] = JsonSerializer.SerializeToElement(4),
            ["gridLayout"] = JsonSerializer.SerializeToElement("[{\"nodeId\":\"vu-1\",\"col\":1,\"row\":1,\"colSpan\":1,\"rowSpan\":3,\"view\":\"vertical\"}]"),
            ["topMost"] = JsonSerializer.SerializeToElement(true),
            ["autoPopup"] = JsonSerializer.SerializeToElement(false),
        };

        await panel.InitializeAsync(new NodeContext(
            "ov-panel-1",
            "studio",
            "OBS Strip",
            parameters,
            (_, _, _, _) => Task.CompletedTask,
            _ => { },
            (_, _) => { },
            (_, st) => lastWidget = JsonSerializer.SerializeToElement(st)), default);

        await panel.StartAsync(default);
        Assert.Equal(2, lastWidget.GetProperty("widgetNodeIds").GetArrayLength());
        Assert.Equal(6, lastWidget.GetProperty("gridCols").GetInt32());
        Assert.Equal(4, lastWidget.GetProperty("gridRows").GetInt32());
        Assert.True(lastWidget.GetProperty("gridLayout").GetString()!.Contains("vertical", StringComparison.Ordinal), "Expected gridLayout view");
        Assert.Equal(0L, lastWidget.GetProperty("openRequestSeq").GetInt64());

        await panel.OnInputAsync("open", new FlowMessage(), default);
        Assert.Equal(1L, lastWidget.GetProperty("openRequestSeq").GetInt64());

        parameters["widgetNodeIds"] = JsonSerializer.SerializeToElement("vu-1; slider-1\nbtn-mute");
        parameters["gridCols"] = JsonSerializer.SerializeToElement(3);
        await panel.OnParametersUpdatedAsync(default);
        Assert.Equal(3, lastWidget.GetProperty("widgetNodeIds").GetArrayLength());
        Assert.Equal(3, lastWidget.GetProperty("gridCols").GetInt32());
    }

    private static async Task TestSquareUiPortContractAsync()
    {
        Assert.True(PortDataType.Ui.IsCompatibleWith(PortDataType.Ui), "Ui must match Ui");
        Assert.True(!PortDataType.Ui.IsCompatibleWith(PortDataType.Any), "Ui must NOT match Any");
        Assert.True(!PortDataType.Ui.IsCompatibleWith(PortDataType.Event), "Ui must NOT match Event");
        Assert.True(!PortDataType.Any.IsCompatibleWith(PortDataType.Ui), "Any must NOT match Ui");

        var reg = new NodeRegistry();
        reg.RegisterPlugin(new ControlsNodesPlugin(), "built-in");
        reg.RegisterPlugin(new BasicNodesPlugin(), "built-in");
        var loc = new NodeLocalizationService(reg, Path.GetTempPath(), devProjectsRoot: null);
        var ru = loc.GetLocalizedCatalog("ru");

        var vuDesc = ru.Single(d => d.TypeId == "controls.vu-meter");
        var vuUiOut = vuDesc.Outputs.SingleOrDefault(p => p.Id == "__ui");
        Assert.NotNull(vuUiOut, "Widget node controls.vu-meter must expose synthetic __ui output");
        Assert.Equal(PortDataType.Ui, vuUiOut!.DataType);

        var ovDesc = ru.Single(d => d.TypeId == "controls.overlay-panel");
        var ovWidgetsIn = ovDesc.Inputs.SingleOrDefault(p => p.Id == "widgets");
        Assert.NotNull(ovWidgetsIn, "controls.overlay-panel must expose widgets Ui input");
        Assert.Equal(PortDataType.Ui, ovWidgetsIn!.DataType);

        var commentDesc = ru.Single(d => d.TypeId == "basic.comment");
        Assert.True(!commentDesc.Outputs.Any(p => p.Id == "__ui"), "Markdown comment must not expose __ui port");

        await using var engine = new FlowEngine(reg);
        var (subId, reader) = engine.Subscribe();
        try
        {
            var doc = new WorkspaceDocument
            {
                Flows =
                [
                    new FlowTab
                    {
                        Id = "f1",
                        Name = "UI Test",
                        Enabled = true,
                        Nodes =
                        [
                            new NodeInstance { Id = "vu1", TypeId = "controls.vu-meter", Title = "VU" },
                            new NodeInstance { Id = "ov1", TypeId = "controls.overlay-panel", Title = "OV" },
                        ],
                        Edges =
                        [
                            new EdgeConnection
                            {
                                Id = "e-ui",
                                FromNodeId = "vu1",
                                FromPortId = "__ui",
                                ToNodeId = "ov1",
                                ToPortId = "widgets",
                            },
                        ],
                    },
                ],
            };
            await engine.DeployAsync(doc, default);
            while (reader.TryRead(out var evt))
            {
                if (evt.Kind == "engine.deployed")
                {
                    var je = JsonSerializer.SerializeToElement(evt.Data);
                    Assert.Equal(0, je.GetProperty("edgeCount").GetInt32());
                }
            }
        }
        finally
        {
            engine.Unsubscribe(subId);
        }
    }

    private static async Task TestVuMeterSetpointPreservesLiveLevelAsync()
    {
        await using var vu = new VuMeterNode();
        var emittedCount = 0;
        JsonElement lastWidget = default;

        await vu.InitializeAsync(new NodeContext(
            "vu1",
            "studio",
            "VU",
            new Dictionary<string, JsonElement>(),
            (_, _, _, _) => { emittedCount++; return Task.CompletedTask; },
            _ => { },
            (_, _) => { },
            (_, st) => lastWidget = JsonSerializer.SerializeToElement(st)), default);

        await vu.StartAsync(default);
        await vu.OnInputAsync("in", new FlowMessage { Payload = 42.0 }, default);
        Assert.Equal(1, emittedCount);
        Assert.Equal(42.0, lastWidget.GetProperty("level").GetDouble());

        await vu.OnInputAsync("setpoint", new FlowMessage { Payload = 75.0 }, default);
        Assert.Equal(1, emittedCount);
        Assert.Equal(42.0, lastWidget.GetProperty("level").GetDouble());
        Assert.Equal(75.0, lastWidget.GetProperty("setpoint").GetDouble());
        Assert.Equal("75%", lastWidget.GetProperty("setpointText").GetString());

        await vu.OnInputAsync("in", new FlowMessage { Payload = 58.0 }, default);
        Assert.Equal(2, emittedCount);
        Assert.Equal(58.0, lastWidget.GetProperty("level").GetDouble());
        Assert.Equal(75.0, lastWidget.GetProperty("setpoint").GetDouble());
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "naseqmen-script-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupTempDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore transient test cleanup lock
        }
    }

    private static void ExecuteSqlite(string path, string sql)
    {
        const int Ok = 0;
        const int OpenReadWriteCreate = 0x00000006;
        var rc = SqliteWriteNative.Open(path, out var db, OpenReadWriteCreate, 0);
        if (rc != Ok)
            throw new IOException($"Failed to open SQLite DB '{path}': rc={rc}");

        try
        {
            rc = SqliteWriteNative.Exec(db, sql, 0, 0, out var errPtr);
            if (rc != Ok)
            {
                var err = errPtr != 0 ? Marshal.PtrToStringUTF8(errPtr) : null;
                if (errPtr != 0) SqliteWriteNative.Free(errPtr);
                throw new IOException($"SQLite exec failed ({rc}): {err}");
            }
        }
        finally
        {
            SqliteWriteNative.Close(db);
        }
    }

    private static class SqliteWriteNative
    {
        private const string Dll = "winsqlite3.dll";

        [DllImport(Dll, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out nint db, int flags, nint vfs);

        [DllImport(Dll, EntryPoint = "sqlite3_exec", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, nint callback, nint arg, out nint errmsg);

        [DllImport(Dll, EntryPoint = "sqlite3_free", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void Free(nint ptr);

        [DllImport(Dll, EntryPoint = "sqlite3_close", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Close(nint db);
    }
}
