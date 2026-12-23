// SPDX-License-Identifier: MIT
extern alias AntigravityAsm;

using System.Diagnostics;
using System.Formats.Cbor;
using System.Runtime.InteropServices;
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Nodes.Codex;
using NaSeqMen.Nodes.Conversations;
using NaSeqMen.Nodes.NaFlexDeck;
using AntigravityNode = AntigravityAsm::NaSeqMen.Nodes.Antigravity;
using AntigravityConv = AntigravityAsm::NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Tests;

internal static class ChatPresenceAndSchemaTests
{
    public static IReadOnlyList<(string Name, Func<Task> Run)> GetTests() =>
    [
        ("1. Codex N / N-1 SQLite schema versioning and unsupported schema degradation", TestCodexSchemaVersioningAsync),
        ("2. Antigravity N-1 SQLite schema compatibility and future status resilience", TestAntigravitySchemaVersioning),
        ("3. Proactive offline hiding and auto-reload on app restart / new data dir", TestPresenceHidingAndRestartAsync),
        ("4. RDS same-session and owner-SID process filtering", TestRdsSessionProbe),
        ("5. Cross-source read chronological ordering & Antigravity receipt persistence", TestCrossSourceChronologicalOrderingAndReceiptsAsync),
        ("6. NaFlexDeck CBOR sources channel encode and parse", TestNaFlexDeckSourcesProtocol),
        ("7. Antigravity UIAutomationClient assembly load and window probe", TestAntigravityUiaAvailability),
    ];

    private static async Task TestCodexSchemaVersioningAsync()
    {
        var dir = CreateTempDir();
        var receipts = Path.Combine(dir, "receipts.json");
        try
        {
            var threadOld = Guid.NewGuid();
            ExecuteSqlite(Path.Combine(dir, "state_4.sqlite"), $"""
                CREATE TABLE threads (id TEXT NOT NULL, title TEXT, updated_at INTEGER);
                INSERT INTO threads (id, title, updated_at) VALUES ('{threadOld:D}', 'Legacy v4 chat', 100);
                """);
            ExecuteSqlite(Path.Combine(dir, "thread_history_1.sqlite"), $"""
                CREATE TABLE thread_turns (thread_id TEXT NOT NULL, turn_id TEXT NOT NULL, status TEXT NOT NULL);
                INSERT INTO thread_turns (thread_id, turn_id, status) VALUES ('{threadOld:D}', 'turn-1', 'completed');
                """);

            var legacyRows = CodexDesktopSource.Read(dir, CancellationToken.None);
            Assert.Equal(1, legacyRows.Length, "Codex N-1 schema row count");
            Assert.Equal("Legacy v4 chat", legacyRows[0].Title, "Codex N-1 title");
            Assert.Equal("ready", legacyRows[0].State, "Codex N-1 state");

            var threadNew = Guid.NewGuid();
            ExecuteSqlite(Path.Combine(dir, "state_6.sqlite"), $"""
                CREATE TABLE threads (
                    id TEXT NOT NULL, name TEXT, title TEXT, model TEXT, reasoning_effort TEXT,
                    archived INTEGER, source TEXT, originator TEXT, recency_at_ms INTEGER
                );
                INSERT INTO threads (id, name, title, model, reasoning_effort, archived, source, originator, recency_at_ms)
                VALUES ('{threadNew:D}', 'New v6 chat', 'Fallback', 'gpt-5.4', 'high', 0, 'vscode', 'Codex Desktop', 200);
                """);
            ExecuteSqlite(Path.Combine(dir, "state_7.sqlite"), """
                CREATE TABLE incompatible_threads_v7 (something TEXT);
                """);
            ExecuteSqlite(Path.Combine(dir, "thread_history_1.sqlite"), $"""
                INSERT INTO thread_turns (thread_id, turn_id, status) VALUES ('{threadNew:D}', 'turn-6', 'inProgress');
                """);

            var newestRows = CodexDesktopSource.Read(dir, CancellationToken.None);
            Assert.Equal(1, newestRows.Length, "Codex N vs N+1 row count");
            Assert.Equal("New v6 chat", newestRows[0].Title, "Should pick state_6 over incompatible state_7 and older state_4");
            Assert.Equal("gpt-5.4", newestRows[0].Model, "Codex v6 model");
            Assert.Equal("high", newestRows[0].ReasoningEffort, "Codex v6 effort");
            Assert.Equal("working", newestRows[0].State, "Codex v6 state");

            // Remove valid state files so only incompatible state_7 remains -> node must report schema_unsupported without crashing.
            File.Delete(Path.Combine(dir, "state_4.sqlite"));
            File.Delete(Path.Combine(dir, "state_6.sqlite"));

            var inbox = new CodexInbox(receipts, static (d, ct) => CodexDesktopSource.Read(d, ct), _ => { });
            await using var node = new CodexChatsNode(inbox, () => new DesktopAppPresence(true, 10, 10, null, dir));
            string? reportedStatus = null;
            var statuses = new List<string?>();
            var parameters = TestHarness.Params(("dataDirectory", dir), ("hideWhenOffline", true));
            await node.InitializeAsync(new NodeContext(
                "codex-schema",
                "test",
                "Codex",
                parameters,
                (_, _, _, _) => Task.CompletedTask,
                _ => { },
                (_, st) =>
                {
                    reportedStatus = st;
                    statuses.Add(st);
                }), CancellationToken.None);

            await node.StartAsync(CancellationToken.None);
            await TestHarness.WaitUntilAsync(() => reportedStatus == "codex.schema_unsupported",
                failMessage: $"Expected codex.schema_unsupported status, got: {string.Join(", ", statuses)}");
            await node.StopAsync(CancellationToken.None);
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    private static Task TestAntigravitySchemaVersioning()
    {
        var dir = CreateTempDir();
        try
        {
            var id1 = Guid.NewGuid();
            var id2 = Guid.NewGuid();
            ExecuteSqlite(Path.Combine(dir, "conversation_summaries.db"), $"""
                CREATE TABLE conversation_summaries (
                    conversation_id TEXT NOT NULL,
                    title TEXT NOT NULL,
                    state TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                INSERT INTO conversation_summaries (conversation_id, title, state, updated_at)
                VALUES
                    ('{id1:D}', 'Old idle chat', 'CASCADE_RUN_STATUS_IDLE', '2026-12-14T08:00:00Z'),
                    ('{id2:D}', 'Future running chat', 'FUTURE_TASK_RUNNING_V2', '2026-12-14T08:05:00Z');
                """);

            var rows = AntigravityNode.AntigravityDesktopSource.Read(dir, CancellationToken.None);
            Assert.Equal(2, rows.Length, "Antigravity N-1 row count");

            var byId = rows.ToDictionary(r => r.ConversationId);
            Assert.Equal("ready", byId[id1].State, "Antigravity idle state");
            Assert.Equal("working", byId[id2].State, "Antigravity future RUNNING state classification");
        }
        finally
        {
            CleanupTempDir(dir);
        }

        return Task.CompletedTask;
    }

    private static async Task TestPresenceHidingAndRestartAsync()
    {
        var dir1 = CreateTempDir();
        var dir2 = CreateTempDir();
        var receipts = Path.Combine(dir1, "codex-receipts.json");

        try
        {
            var agOnline = true;
            var agPid = 101;
            nint agHwnd = 1001;
            var agDiscoveredDir = dir1;
            var agChatLabel = "AG Initial";

            var codexOnline = true;
            var codexChats = new[]
            {
                new ChatNotification(new string('c', 64), "Codex Active", "ready", Guid.NewGuid(), "turn-c"),
            };

            await using var inboxNode = new AntigravityNode.ChatInboxNode();
            JsonElement latestList = default;
            string[]? latestOnlineSources = null;
            string? inboxStatus = null;

            await inboxNode.InitializeAsync(new NodeContext(
                "inbox",
                "test",
                "Inbox",
                new Dictionary<string, JsonElement>(),
                (_, port, msg, _) =>
                {
                    if (port == "notifications")
                    {
                        latestList = (JsonElement)msg.Payload!;
                        latestOnlineSources = msg.Properties.TryGetValue("onlineSources", out var val) ? val as string[] : null;
                    }
                    return Task.CompletedTask;
                },
                _ => { },
                (_, st) => inboxStatus = st), CancellationToken.None);

            await using var agNode = new AntigravityNode.AntigravityChatsNode(
                () => new AntigravityConv.DesktopAppPresence(agOnline, agPid, agHwnd, null, agDiscoveredDir),
                (dataDir, _) =>
                {
                    var label = string.Equals(dataDir, dir2, StringComparison.OrdinalIgnoreCase)
                        ? "AG Reloaded Profile"
                        : agChatLabel;
                    return
                    [
                        new AntigravityNode.AntigravityConversation(
                            new string('a', 64),
                            Guid.NewGuid(),
                            label,
                            "ready",
                            DateTimeOffset.UtcNow,
                            null),
                    ];
                });

            await agNode.InitializeAsync(new NodeContext(
                "ag",
                "test",
                "Antigravity",
                TestHarness.Params(("hideWhenOffline", true)),
                (_, port, msg, _) => port == "notifications" ? inboxNode.OnInputAsync("snapshot", msg, CancellationToken.None) : Task.CompletedTask,
                _ => { },
                (_, _) => { }), CancellationToken.None);

            var codexInbox = new CodexInbox(receipts, (_, _) => codexChats, _ => { });
            await using var codexNode = new CodexChatsNode(
                codexInbox,
                () => new DesktopAppPresence(codexOnline, 202, 2002, null, dir1));

            await codexNode.InitializeAsync(new NodeContext(
                "codex",
                "test",
                "Codex",
                TestHarness.Params(("hideWhenOffline", true)),
                (_, port, msg, _) => port == "notifications" ? inboxNode.OnInputAsync("snapshot", msg, CancellationToken.None) : Task.CompletedTask,
                _ => { },
                (_, _) => { }), CancellationToken.None);

            await agNode.StartAsync(CancellationToken.None);
            await codexNode.StartAsync(CancellationToken.None);
            // Deliberately start inboxNode after sources to verify DeployAsync ordering never drops early snapshots.
            await inboxNode.StartAsync(CancellationToken.None);

            // Both online initially
            await TestHarness.WaitUntilAsync(
                () => latestList.ValueKind == JsonValueKind.Array &&
                      latestList.GetArrayLength() == 2 &&
                      latestOnlineSources is { Length: 2 },
                failMessage: "Expected both Antigravity and Codex chats to appear initially.");
            Assert.Equal("desktop.sources_online|Antigravity, Codex", inboxStatus);

            // Simulate Antigravity closing / updating -> its chats must hide immediately
            agOnline = false;
            agPid = 0;
            agHwnd = 0;
            agDiscoveredDir = null!;
            await agNode.OnInputAsync("read", new FlowMessage(), CancellationToken.None);

            await TestHarness.WaitUntilAsync(
                () => latestList.ValueKind == JsonValueKind.Array &&
                      latestList.GetArrayLength() == 1 &&
                      latestOnlineSources is ["codex"],
                failMessage: "Expected Antigravity chats to be hidden while offline.");
            Assert.Equal("Codex Active", latestList[0].GetProperty("title").GetString());
            Assert.Equal("desktop.sources_online|Codex", inboxStatus);

            // Simulate Antigravity relaunching after update with a new PID and new discovered profile path
            agOnline = true;
            agPid = 999;
            agHwnd = 9999;
            agDiscoveredDir = dir2;
            await agNode.OnInputAsync("read", new FlowMessage(), CancellationToken.None);

            await TestHarness.WaitUntilAsync(
                () => latestList.ValueKind == JsonValueKind.Array &&
                      latestList.GetArrayLength() == 2 &&
                      latestOnlineSources is { Length: 2 },
                failMessage: "Expected Antigravity chats to reload automatically after restart.");

            var titles = Enumerable.Range(0, latestList.GetArrayLength())
                .Select(i => latestList[i].GetProperty("title").GetString())
                .ToArray();
            Assert.True(titles.Contains("AG Reloaded Profile"), "Expected reloaded data directory content after restart.");
            Assert.True(titles.Contains("Codex Active"), "Codex chat should remain in combined list.");
            Assert.Equal("desktop.sources_online|Antigravity, Codex", inboxStatus);

            await agNode.StopAsync(CancellationToken.None);
            await codexNode.StopAsync(CancellationToken.None);
            await inboxNode.StopAsync(CancellationToken.None);
        }
        finally
        {
            CleanupTempDir(dir1);
            CleanupTempDir(dir2);
        }
    }

    private static Task TestRdsSessionProbe()
    {
        using var current = Process.GetCurrentProcess();
        Assert.True(DesktopProcessProbe.IsSameSessionAndUser(current),
            "Current process must match current Windows session and user SID.");

        if (OperatingSystem.IsWindows() && nint.Size == 8)
        {
            var ok = DesktopProcessProbe.TryReadProcessParameters(current.Id, out var cmdLine, out var env);
            Assert.True(ok, "Expected PEB read to succeed for current 64-bit process.");
            Assert.NotNull(cmdLine, "Expected non-null commandLine for current process.");
            Assert.NotNull(env, "Expected non-null environment dictionary for current process.");
            Assert.True(env!.ContainsKey("PATH") || env.ContainsKey("SystemRoot"),
                "Expected standard environment variables in parsed PEB environment block.");
        }

        return Task.CompletedTask;
    }

    private static async Task TestCrossSourceChronologicalOrderingAndReceiptsAsync()
    {
        var dir = CreateTempDir();
        var codexReceiptsPath = Path.Combine(dir, "codex-receipts.json");
        var agReceiptsPath = Path.Combine(dir, "ag-receipts.json");

        try
        {
            var now = DateTimeOffset.UtcNow;
            var oldCodexId = Guid.NewGuid();
            var oldCodex = new ChatNotification(
                new string('1', 64), "Codex Old Read", "ready", oldCodexId, "turn-old",
                RecencyAt: now.AddDays(-3));

            // Create and open old Codex chat first, wait a moment, or give it an older RecencyAt
            var codexInbox = new CodexInbox(codexReceiptsPath, (_, _) => [oldCodex], _ => { });
            // Seed old receipt via Snapshot + open, then rewrite OpenedAt to 3 days ago via JSON or test Project directly + receipts persistence
            var agId = new string('2', 64);
            var agViewedRecent = now.AddMinutes(-10);
            var agOldTime = now.AddDays(-10);

            // Verify AntigravityReceipts persistence across instances
            var receipts1 = new AntigravityNode.AntigravityReceipts(agReceiptsPath);
            var customOpen = now.AddMinutes(-2);
            receipts1.RecordOpen(agId, customOpen);

            var receipts2 = new AntigravityNode.AntigravityReceipts(agReceiptsPath);
            var loaded = receipts2.LoadAll();
            Assert.True(loaded.TryGetValue(agId, out var persistedAt), "Persisted Antigravity receipt missing");
            Assert.Close(customOpen.ToUnixTimeMilliseconds(), persistedAt.ToUnixTimeMilliseconds(), 5, "Persisted timestamp");

            // Check AntigravityChatsNode.Project uses Viewed timestamp even without openedFromGraph, and prefers newer openedFromGraph
            var agConv = new AntigravityNode.AntigravityConversation(
                agId, Guid.NewGuid(), "AG Recent Viewed", "read", agOldTime, agViewedRecent);
            var agRowsNoReceipts = AntigravityNode.AntigravityChatsNode.Project([agConv], null);
            Assert.Equal(agViewedRecent, agRowsNoReceipts[0].OpenedAt, "Read row should use native Viewed timestamp");

            var agRowsWithReceipt = AntigravityNode.AntigravityChatsNode.Project([agConv], loaded);
            Assert.Equal(customOpen, agRowsWithReceipt[0].OpenedAt, "Newer graph open receipt overrides older Viewed timestamp");

            // Combined Inbox check: recent Antigravity (10m ago) ranks ABOVE Codex read row from 3 days ago
            await using var inboxNode = new AntigravityNode.ChatInboxNode();
            JsonElement combined = default;
            await inboxNode.InitializeAsync(new NodeContext(
                "inbox-order", "test", "Inbox", new Dictionary<string, JsonElement>(),
                (_, port, msg, _) =>
                {
                    if (port == "notifications") combined = (JsonElement)msg.Payload!;
                    return Task.CompletedTask;
                },
                _ => { }, (_, _) => { }), CancellationToken.None);

            var agMsg = new FlowMessage
            {
                Payload = JsonSerializer.SerializeToElement(agRowsNoReceipts.Select(r => new
                {
                    id = r.Id, title = r.Title, state = r.State, source = r.Source, openedAt = r.OpenedAt,
                    model = r.Model, reasoningEffort = r.ReasoningEffort
                }))
            };
            agMsg.Properties["chatSource"] = "antigravity";
            agMsg.Properties["sourceOnline"] = true;

            // Codex row already read in Codex Desktop 3 days ago (RecencyAt = -3 days)
            var codexReadRow = oldCodex with { DesktopUnread = false };
            var codexInbox3Days = new CodexInbox(codexReceiptsPath, (_, _) => [codexReadRow], _ => { });
            var codexRows = codexInbox3Days.Snapshot(null, CancellationToken.None);
            Assert.Equal("read", codexRows[0].State);
            Assert.Equal(oldCodex.RecencyAt, codexRows[0].OpenedAt, "Codex read row should inherit RecencyAt when not clicked from panel");

            var codexMsg = new FlowMessage
            {
                Payload = JsonSerializer.SerializeToElement(codexRows.Select(r => new
                {
                    id = r.Id, title = r.Title, state = "read", source = "codex", openedAt = r.OpenedAt,
                    model = r.Model, reasoningEffort = r.ReasoningEffort
                }))
            };
            codexMsg.Properties["chatSource"] = "codex";
            codexMsg.Properties["sourceOnline"] = true;

            await inboxNode.OnInputAsync("snapshot", codexMsg, CancellationToken.None);
            await inboxNode.OnInputAsync("snapshot", agMsg, CancellationToken.None);

            Assert.Equal(2, combined.GetArrayLength(), "Combined row count");
            Assert.Equal("AG Recent Viewed", combined[0].GetProperty("title").GetString(),
                "Recent Antigravity read row must appear before 3-day-old Codex read row");
            Assert.Equal("Codex Old Read", combined[1].GetProperty("title").GetString());
        }
        finally
        {
            CleanupTempDir(dir);
        }
    }

    private static Task TestNaFlexDeckSourcesProtocol()
    {
        var parsedFromObj = PanelProtocol.ParseSources(JsonSerializer.SerializeToElement(new
        {
            online = new[] { "codex", "antigravity", "codex", "bad source" }
        }));
        Assert.Equal(2, parsedFromObj.Length, "Parsed unique valid sources count");
        Assert.Equal("antigravity", parsedFromObj[0]);
        Assert.Equal("codex", parsedFromObj[1]);

        var mappedExternal = PanelProtocol.ParseSources(new[] { "spla", "codex" }, supportsCustomSources: false);
        Assert.Equal(2, mappedExternal.Length);
        Assert.Equal("claude", mappedExternal[0]);
        Assert.Equal("codex", mappedExternal[1]);

        var passThroughCustom = PanelProtocol.ParseSources(new[] { "spla", "codex" }, supportsCustomSources: true);
        Assert.Equal(2, passThroughCustom.Length);
        Assert.Equal("codex", passThroughCustom[0]);
        Assert.Equal("spla", passThroughCustom[1]);

        var state = new PanelState(1, true, "", "dev-1", "desk", 2, 7, ["studio", "desk"], ["notifications", "open", "trigger", "sources"], "dark");
        var bytes = PanelProtocol.WriteSourcesCommand(42, state, parsedFromObj);

        var reader = new CborReader(bytes, CborConformanceMode.Strict);
        Assert.Equal(3, reader.ReadStartArray(), "CBOR top array");
        Assert.Equal(1, reader.ReadInt32(), "version");
        Assert.Equal(PanelProtocol.Write, reader.ReadInt32(), "op Write");
        Assert.Equal(5, reader.ReadStartMap(), "payload map count");

        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        string[]? decodedSources = null;
        for (var i = 0; i < 5; i++)
        {
            var key = reader.ReadTextString();
            switch (key)
            {
                case "request":
                case "generation":
                    seen[key] = reader.ReadInt32().ToString();
                    break;
                case "profile":
                case "channel":
                    seen[key] = reader.ReadTextString();
                    break;
                case "value":
                    var count = reader.ReadStartArray();
                    Assert.Equal(2, count, "sources array length");
                    decodedSources = [reader.ReadTextString(), reader.ReadTextString()];
                    reader.ReadEndArray();
                    break;
                default:
                    throw new TestAssertionException($"Unexpected CBOR key: {key}");
            }
        }
        reader.ReadEndMap();
        reader.ReadEndArray();
        Assert.Equal(0, reader.BytesRemaining, "trailing bytes");
        Assert.Equal("42", seen["request"]);
        Assert.Equal("desk", seen["profile"]);
        Assert.Equal("7", seen["generation"]);
        Assert.Equal("sources", seen["channel"]);
        Assert.Equal("antigravity", decodedSources![0]);
        Assert.Equal("codex", decodedSources![1]);

        return Task.CompletedTask;
    }

    private static Task TestAntigravityUiaAvailability()
    {
        var asm = typeof(System.Windows.Automation.AutomationElement).Assembly;
        Assert.Contains("UIAutomationClient", asm.FullName ?? string.Empty, "UIAutomationClient assembly");

        var presence = AntigravityNode.AntigravityWindow.ProbePresence();
        Assert.True(presence.ProcessId >= 0, "ProbePresence returned valid processId");
        return Task.CompletedTask;
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), $"naseqmen-chat-test-{Guid.NewGuid():N}");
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
