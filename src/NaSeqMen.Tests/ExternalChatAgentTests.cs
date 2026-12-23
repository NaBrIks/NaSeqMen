// SPDX-License-Identifier: MIT
extern alias AntigravityAsm;

using System.Collections.Concurrent;
using System.Formats.Cbor;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NaSeqMen.Core.Graph;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Engine;
using NaSeqMen.Nodes.Basic;
using NaSeqMen.Nodes.Controls;
using NaSeqMen.Nodes.NaFlexDeck;
using AntigravityNode = AntigravityAsm::NaSeqMen.Nodes.Antigravity;

namespace NaSeqMen.Tests;

internal static class ExternalChatAgentTests
{
    private sealed class MockExternalAgentHub : IAsyncDisposable
    {
        private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private readonly TcpListener _listener;
        private readonly string? _expectedToken;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptTask;
        private readonly ConcurrentQueue<string> _receivedCommands = new();
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        private volatile TcpClient? _activeTcp;
        private volatile WebSocket? _activeSocket;
        private int _schemaVersion;
        private int _disposed;
        private string _chatState = "attention";

        public MockExternalAgentHub(string? expectedToken = null, int schemaVersion = 1)
        {
            _expectedToken = expectedToken;
            _schemaVersion = schemaVersion;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        public int Port { get; }
        public string? LastRequestLine { get; private set; }
        public string? LastAuthorizationHeader { get; private set; }
        public IReadOnlyList<string> ReceivedCommands => _receivedCommands.ToArray();
        public bool IsClientConnected => _activeSocket is { State: WebSocketState.Open };

        public string BuildSnapshotJson() => JsonSerializer.Serialize(new
        {
            schemaVersion = _schemaVersion,
            source = new { id = "extagent", name = "ExtAgent" },
            chats = new[]
            {
                new
                {
                    id = "ext-chat-1",
                    title = "Build firmware",
                    state = _chatState,
                    updatedAt = DateTimeOffset.UtcNow.AddMinutes(-2).ToString("O"),
                    openedAt = _chatState == "read" ? DateTimeOffset.UtcNow.ToString("O") : (string?)null,
                    workspace = "NaFlexDeck",
                    model = "gpt-5",
                    reasoningEffort = "high",
                    isPinned = true,
                    badge = _chatState == "attention" ? "ask" : "",
                    prompt = _chatState == "attention" ? "Approve flash?" : "",
                },
            },
        });

        public async Task DisconnectClientsAsync()
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            var ws = _activeSocket;
            if (ws is { State: WebSocketState.Open })
            {
                try
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "shutdown", closeCts.Token).ConfigureAwait(false);
                }
                catch { }
            }
            try { _activeTcp?.Close(); } catch { }
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
                catch { break; }
                _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
            }
        }

        private async Task HandleClientAsync(TcpClient tcp, CancellationToken ct)
        {
            using var _ = tcp;
            _activeTcp = tcp;
            await using var stream = tcp.GetStream();
            var head = await ReadHttpHeadAsync(stream, ct).ConfigureAwait(false);
            if (head is null)
                return;

            var lines = head.Split("\r\n");
            LastRequestLine = lines[0];
            LastAuthorizationHeader = lines
                .FirstOrDefault(l => l.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))?
                ["Authorization:".Length..].Trim();

            if (!string.IsNullOrEmpty(_expectedToken) &&
                !string.Equals(LastAuthorizationHeader, "Bearer " + _expectedToken, StringComparison.Ordinal))
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 401 Unauthorized\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), ct)
                    .ConfigureAwait(false);
                return;
            }

            if (!TryExtractKey(lines, out var wsKey))
                return;

            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey + WebSocketGuid)));
            var upgrade =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(upgrade), ct).ConfigureAwait(false);

            using var ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(30));
            _activeSocket = ws;
            try
            {
                await SendTextAsync(ws, BuildSnapshotJson(), ct).ConfigureAwait(false);

                var buf = new byte[8192];
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    int offset = 0;
                    ValueWebSocketReceiveResult res;
                    do
                    {
                        res = await ws.ReceiveAsync(buf.AsMemory(offset), ct).ConfigureAwait(false);
                        if (res.MessageType == WebSocketMessageType.Close)
                        {
                            if (ws.State == WebSocketState.CloseReceived)
                                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct).ConfigureAwait(false);
                            return;
                        }
                        offset += res.Count;
                    }
                    while (!res.EndOfMessage);

                    var msg = Encoding.UTF8.GetString(buf, 0, offset);
                    _receivedCommands.Enqueue(msg);
                    using var doc = JsonDocument.Parse(msg);
                    var cmd = doc.RootElement.TryGetProperty("cmd", out var cmdEl) ? cmdEl.GetString() : null;
                    if (cmd == "open")
                    {
                        _chatState = "read";
                        await SendTextAsync(ws, BuildSnapshotJson(), ct).ConfigureAwait(false);
                    }
                }
            }
            catch
            {
                // Client disconnected or server shutting down.
            }
            finally
            {
                Interlocked.CompareExchange(ref _activeSocket, null, ws);
                Interlocked.CompareExchange(ref _activeTcp, null, tcp);
            }
        }

        private async Task SendTextAsync(WebSocket ws, string json, CancellationToken ct)
        {
            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private static async Task<string?> ReadHttpHeadAsync(NetworkStream stream, CancellationToken ct)
        {
            var sb = new StringBuilder();
            var buf = new byte[1024];
            while (sb.Length < 8192)
            {
                int n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
                if (n <= 0) return null;
                sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                if (sb.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                    return sb.ToString();
            }
            return null;
        }

        private static bool TryExtractKey(string[] lines, out string key)
        {
            foreach (var line in lines)
            {
                const string prefix = "Sec-WebSocket-Key:";
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    key = line[prefix.Length..].Trim();
                    return key.Length > 0;
                }
            }
            key = "";
            return false;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            await DisconnectClientsAsync().ConfigureAwait(false);
            await _cts.CancelAsync().ConfigureAwait(false);
            _listener.Stop();
            await _acceptTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _cts.Dispose();
        }
    }

    public static IReadOnlyList<(string Name, Func<Task> Run)> GetTests() =>
    [
        ("1. runtime.json discovery, activeOnly, Bearer token, dynamic inbox/monitor & PanelProtocol compatibility", TestDiscoveryPipelineAndPanelCompatAsync),
        ("2. Open and stop commands over WebSocket with read state pushback", TestOpenAndStopCommandsAsync),
        ("3. Hub disconnect hides offline chats and unsupported schemaVersion degrades cleanly", TestOfflineAndUnsupportedSchemaAsync),
    ];

    private static FlowEngine CreateEngine()
    {
        var registry = new NodeRegistry();
        registry.RegisterPlugin(new BasicNodesPlugin());
        registry.RegisterPlugin(new ControlsNodesPlugin());
        registry.RegisterPlugin(new AntigravityNode.AntigravityNodesPlugin());
        return new FlowEngine(registry);
    }

    private static async Task TestDiscoveryPipelineAndPanelCompatAsync()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "naseqmen-extagent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var runtimePath = Path.Combine(tempDir, "runtime.json");
        await using var hub = new MockExternalAgentHub(expectedToken: "hub-secret-123");
        await using var engine = CreateEngine();

        try
        {
            File.WriteAllText(runtimePath, JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                source = new { id = "extagent", name = "ExtAgent" },
                pid = Environment.ProcessId,
                url = $"http://127.0.0.1:{hub.Port}",
                chatsUrl = $"http://127.0.0.1:{hub.Port}/api/v1/chats",
                wsUrl = $"ws://127.0.0.1:{hub.Port}/api/v1/chats/ws",
                token = "hub-secret-123",
            }));

            var ws = TestHarness.Workspace(
                [
                    TestHarness.Node("agent", "desktop.chat-agent",
                        ("runtimeJsonPath", runtimePath),
                        ("activeOnly", true),
                        ("hideWhenOffline", true)),
                    TestHarness.Node("inbox", "desktop.chat-inbox"),
                    TestHarness.Node("monitor", "desktop.chat-panel"),
                    TestHarness.Node("dbg", "basic.debug", ("active", true), ("label", "NOTIF")),
                ],
                [
                    TestHarness.Edge("agent", "notifications", "inbox", "snapshot"),
                    TestHarness.Edge("inbox", "notifications", "monitor", "notifications"),
                    TestHarness.Edge("inbox", "sources", "monitor", "sources"),
                    TestHarness.Edge("inbox", "notifications", "dbg", "in"),
                ]);

            await engine.DeployAsync(ws);
            await TestHarness.WaitUntilAsync(
                () => engine.GetNodeStatuses().GetValueOrDefault("agent") == "desktop.agent_connected|ExtAgent",
                failMessage: "ExternalChatAgentNode did not connect using runtime.json.");

            Assert.Contains("?activeOnly=true", hub.LastRequestLine ?? "", "Expected ?activeOnly=true in WS handshake");
            Assert.Equal("Bearer hub-secret-123", hub.LastAuthorizationHeader, "Expected Bearer token from runtime.json");

            await TestHarness.WaitUntilAsync(() =>
            {
                var mon = TestHarness.GetWidgetJson(engine, "monitor");
                return mon is { } j &&
                       j.GetProperty("counts").GetProperty("total").GetInt32() == 1 &&
                       j.GetProperty("counts").GetProperty("bySource").TryGetProperty("extagent", out var ext) &&
                       ext.GetProperty("attention").GetInt32() == 1;
            }, failMessage: "Monitor did not show dynamic extagent attention count.");

            var monitorState = TestHarness.GetWidgetJson(engine, "monitor")!.Value;
            var firstRow = monitorState.GetProperty("rows")[0];
            Assert.Equal("extagent", firstRow.GetProperty("source").GetString());
            Assert.Contains("★", firstRow.GetProperty("detail").GetString() ?? "");
            Assert.Contains("ask", firstRow.GetProperty("detail").GetString() ?? "");

            // Verify PanelProtocol accepts dynamic source and maps cleanly for standard firmware without throwing.
            var rawNotifPayload = engine.GetDebugHistory().Last(e => e.NodeId == "dbg").Payload;
            var parsedRows = PanelProtocol.Rows(rawNotifPayload);
            Assert.Equal(1, parsedRows.Count);
            Assert.Equal("extagent", parsedRows[0].Source);

            var panelState = new PanelState(1, true, "", "naflexdeck-test", "desk", 2, 1, ["studio", "desk"],
                ["open", "notifications", "trigger", "sources", "details"], "dark");
            var cbor = PanelProtocol.Command(PanelProtocol.Write, 1, panelState, null, new NotificationChunk(parsedRows, 0));
            Assert.True(cbor.Length > 0, "PanelProtocol.Command must encode dynamic source rows cleanly");
            var wireSources = PanelProtocol.ParseSources(new[] { "extagent" });
            Assert.Equal("claude", wireSources[0], "Standard firmware without custom_sources falls back to 3rd source slot");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static async Task TestOpenAndStopCommandsAsync()
    {
        await using var hub = new MockExternalAgentHub();
        await using var engine = CreateEngine();

        var ws = TestHarness.Workspace(
            [
                TestHarness.Node("agent", "desktop.chat-agent", ("wsUrl", $"ws://127.0.0.1:{hub.Port}/api/v1/chats/ws")),
                TestHarness.Node("inbox", "desktop.chat-inbox"),
                TestHarness.Node("monitor", "desktop.chat-panel"),
                TestHarness.Node("stopBtn", "controls.button", ("payload", "ext-chat-1")),
            ],
            [
                TestHarness.Edge("agent", "notifications", "inbox", "snapshot"),
                TestHarness.Edge("inbox", "notifications", "monitor", "notifications"),
                TestHarness.Edge("inbox", "sources", "monitor", "sources"),
                TestHarness.Edge("monitor", "open", "inbox", "open"),
                TestHarness.Edge("inbox", "open", "agent", "open"),
                TestHarness.Edge("stopBtn", "press", "agent", "stop"),
            ]);

        await engine.DeployAsync(ws);
        await TestHarness.WaitUntilAsync(
            () => TestHarness.GetWidgetJson(engine, "monitor") is { } j &&
                  j.GetProperty("counts").GetProperty("attention").GetInt32() == 1,
            failMessage: "Initial attention state did not arrive.");

        var openOk = await engine.InteractNodeAsync("monitor", "open", JsonSerializer.SerializeToElement(new { id = "ext-chat-1" }));
        Assert.True(openOk, "monitor.open interact should succeed");

        await TestHarness.WaitUntilAsync(
            () => TestHarness.GetWidgetJson(engine, "monitor") is { } j &&
                  j.GetProperty("counts").GetProperty("read").GetInt32() == 1,
            failMessage: "Opening chat should send WS cmd='open' and receive updated 'read' state.");

        var stopOk = await engine.InteractNodeAsync("stopBtn", "press", null);
        Assert.True(stopOk, "stopBtn interact should succeed");

        await TestHarness.WaitUntilAsync(
            () => hub.ReceivedCommands.Any(c => c.Contains("\"cmd\":\"stop\"", StringComparison.Ordinal) &&
                                                c.Contains("\"ext-chat-1\"", StringComparison.Ordinal)),
            failMessage: "Expected stop command JSON on agent WebSocket.");
    }

    private static async Task TestOfflineAndUnsupportedSchemaAsync()
    {
        await using var hub = new MockExternalAgentHub(schemaVersion: 1);
        await using var engine = CreateEngine();

        var ws = TestHarness.Workspace(
            [
                TestHarness.Node("agent", "desktop.chat-agent",
                    ("wsUrl", $"ws://127.0.0.1:{hub.Port}/api/v1/chats/ws"),
                    ("hideWhenOffline", true)),
                TestHarness.Node("inbox", "desktop.chat-inbox"),
                TestHarness.Node("monitor", "desktop.chat-panel"),
            ],
            [
                TestHarness.Edge("agent", "notifications", "inbox", "snapshot"),
                TestHarness.Edge("inbox", "notifications", "monitor", "notifications"),
                TestHarness.Edge("inbox", "sources", "monitor", "sources"),
            ]);

        await engine.DeployAsync(ws);
        await TestHarness.WaitUntilAsync(
            () => TestHarness.GetWidgetJson(engine, "monitor") is { } j &&
                  j.GetProperty("counts").GetProperty("total").GetInt32() == 1,
            failMessage: "Expected initial chat before offline test.");

        await hub.DisposeAsync();
        await TestHarness.WaitUntilAsync(
            () => TestHarness.GetWidgetJson(engine, "monitor") is { } j &&
                  j.GetProperty("counts").GetProperty("total").GetInt32() == 0,
            timeoutMs: 6000,
            failMessage: "Disconnecting hub with hideWhenOffline=true must clear monitor rows.");

        await using var badHub = new MockExternalAgentHub(schemaVersion: 99);
        var ws2 = TestHarness.Workspace(
            [
                TestHarness.Node("agent", "desktop.chat-agent",
                    ("wsUrl", $"ws://127.0.0.1:{badHub.Port}/api/v1/chats/ws")),
            ],
            []);
        await engine.DeployAsync(ws2);
        await TestHarness.WaitUntilAsync(
            () => engine.GetNodeStatuses().GetValueOrDefault("agent") == "desktop.agent_schema_unsupported",
            failMessage: "Unsupported schemaVersion should report desktop.agent_schema_unsupported.");
    }
}
