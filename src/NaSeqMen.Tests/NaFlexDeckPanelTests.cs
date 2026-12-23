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
using NaSeqMen.Engine;
using NaSeqMen.Nodes.Basic;
using NaSeqMen.Nodes.NaFlexDeck;

namespace NaSeqMen.Tests;

internal static class NaFlexDeckPanelTests
{
    private sealed record CapturedCommand(int Operation, int RequestId, string? Channel, int? Offset, int? Total, int? ValueCount);

    private sealed class MockPanelServer : IAsyncDisposable
    {
        private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptTask;
        private readonly TaskCompletionSource _closeReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _readReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<CapturedCommand> _commands = new();

        public MockPanelServer(bool return503 = false)
        {
            Return503 = return503;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        public int Port { get; }
        public bool Return503 { get; set; }
        public Task CloseReceivedTask => _closeReceived.Task;
        public Task ReadReceivedTask => _readReceived.Task;
        public IReadOnlyList<CapturedCommand> Commands => _commands.ToArray();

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
            await using var stream = tcp.GetStream();
            var requestText = await ReadHttpHeadAsync(stream, ct).ConfigureAwait(false);
            if (requestText is null)
                return;

            if (Return503)
            {
                const string resp503 =
                    "HTTP/1.1 503 Response\r\n" +
                    "Connection: close\r\n" +
                    "Content-Length: 30\r\n" +
                    "Content-Type: text/plain; charset=utf-8\r\n" +
                    "Retry-After: 1\r\n\r\nWebSocket capacity unavailable";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(resp503), ct).ConfigureAwait(false);
                return;
            }

            if (!TryExtractKey(requestText, out var wsKey))
                return;

            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey + WebSocketGuid)));
            var upgrade =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(upgrade), ct).ConfigureAwait(false);

            using var ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(30));

            // Send hello [1, 0, "NaFlexDeck"]
            await ws.SendAsync(EncodeHello(), WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);

            var buffer = new byte[16 * 1024];
            while (ws.State is WebSocketState.Open or WebSocketState.CloseSent && !ct.IsCancellationRequested)
            {
                int offset = 0;
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer.AsMemory(offset), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        _closeReceived.TrySetResult();
                        if (ws.State == WebSocketState.CloseReceived)
                            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct).ConfigureAwait(false);
                        return;
                    }
                    offset += result.Count;
                }
                while (!result.EndOfMessage);

                var cmd = DecodeCommand(buffer.AsMemory(0, offset));
                _commands.Enqueue(cmd);
                if (cmd.Operation == PanelProtocol.Read)
                    _readReceived.TrySetResult();

                await ws.SendAsync(EncodeStateReply(cmd.RequestId), WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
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

        private static bool TryExtractKey(string head, out string key)
        {
            foreach (var line in head.Split("\r\n"))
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

        private static byte[] EncodeHello()
        {
            var w = new CborWriter();
            w.WriteStartArray(3);
            w.WriteInt32(1);
            w.WriteInt32(0);
            w.WriteTextString("NaFlexDeck");
            w.WriteEndArray();
            return w.Encode();
        }

        private static byte[] EncodeStateReply(int requestId)
        {
            var w = new CborWriter();
            w.WriteStartArray(3);
            w.WriteInt32(1);
            w.WriteInt32(15);
            w.WriteStartMap(10);
            w.WriteTextString("request"); w.WriteInt32(requestId);
            w.WriteTextString("ok"); w.WriteBoolean(true);
            w.WriteTextString("error"); w.WriteTextString("");
            w.WriteTextString("device"); w.WriteTextString("naflexdeck-test");
            w.WriteTextString("profile"); w.WriteTextString("desk");
            w.WriteTextString("revision"); w.WriteInt32(2);
            w.WriteTextString("generation"); w.WriteInt32(1);
            w.WriteTextString("profiles"); w.WriteStartArray(2); w.WriteTextString("studio"); w.WriteTextString("desk"); w.WriteEndArray();
            w.WriteTextString("channels"); w.WriteStartArray(5);
            w.WriteTextString("notifications"); w.WriteTextString("open"); w.WriteTextString("trigger");
            w.WriteTextString("sources"); w.WriteTextString("details");
            w.WriteEndArray();
            w.WriteTextString("theme"); w.WriteTextString("dark");
            w.WriteEndMap();
            w.WriteEndArray();
            return w.Encode();
        }

        private static CapturedCommand DecodeCommand(ReadOnlyMemory<byte> bytes)
        {
            var r = new CborReader(bytes, CborConformanceMode.Strict);
            r.ReadStartArray();
            r.ReadInt32();
            int op = r.ReadInt32();
            int mapLen = r.ReadStartMap() ?? 0;
            int req = 0;
            string? channel = null;
            int? offset = null;
            int? total = null;
            int? count = null;
            for (int i = 0; i < mapLen; i++)
            {
                var k = r.ReadTextString();
                switch (k)
                {
                    case "request": req = r.ReadInt32(); break;
                    case "channel": channel = r.ReadTextString(); break;
                    case "offset": offset = r.ReadInt32(); break;
                    case "total": total = r.ReadInt32(); break;
                    case "value":
                        int arrLen = r.ReadStartArray() ?? 0;
                        count = arrLen;
                        for (int j = 0; j < arrLen; j++)
                            r.SkipValue();
                        r.ReadEndArray();
                        break;
                    default: r.SkipValue(); break;
                }
            }
            r.ReadEndMap();
            r.ReadEndArray();
            return new CapturedCommand(op, req, channel, offset, total, count);
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            _listener.Stop();
            await _acceptTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _cts.Dispose();
        }
    }

    public static IReadOnlyList<(string Name, Func<Task> Run)> GetTests() =>
    [
        ("1. Graceful WebSocket close on StopAsync without RST zombie", TestGracefulCloseAsync),
        ("2. Notification maxNotifications cap and duplicate snapshot/sources suppression", TestCapAndDedupAsync),
        ("3. Offline passive notifications do not spam error, explicit commands still error, and 503 maps to busy", TestOfflineAnd503Async),
    ];

    private static FlowEngine CreatePanelEngine()
    {
        var registry = new NodeRegistry();
        registry.RegisterPlugin(new BasicNodesPlugin());
        registry.RegisterPlugin(new PanelPlugin());
        return new FlowEngine(registry);
    }

    private static PanelNode GetPanelNode(FlowEngine engine, string id)
    {
        var field = typeof(FlowEngine).GetField("_runningNodes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var dict = (System.Collections.IDictionary)field.GetValue(engine)!;
        var running = dict[id]!;
        return (PanelNode)running.GetType().GetProperty("Node")!.GetValue(running)!;
    }

    private static JsonElement BuildNotifications(int count, string suffix = "")
    {
        var rows = new object[count];
        for (int i = 0; i < count; i++)
        {
            rows[i] = new
            {
                id = $"chat-{i:D3}",
                title = $"Chat {i}{suffix}",
                state = i == 0 ? "working" : "ready",
                source = "codex",
                model = "gpt-5",
                reasoningEffort = "high",
                context = "NaSeqMen",
                detail = "1m",
            };
        }
        return JsonSerializer.SerializeToElement(rows);
    }

    private static async Task TestGracefulCloseAsync()
    {
        const string tokenEnv = "NASEQMEN_TEST_PANEL_TOKEN_1";
        Environment.SetEnvironmentVariable(tokenEnv, "test-secret");
        await using var server = new MockPanelServer();
        await using var engine = CreatePanelEngine();
        try
        {
            var ws = TestHarness.Workspace(
                [
                    TestHarness.Node("deck", "naflexdeck.panel",
                        ("endpoint", $"ws://127.0.0.1:{server.Port}/ws"),
                        ("tokenEnv", tokenEnv),
                        ("deviceId", "naflexdeck-test"),
                        ("profiles", "studio,desk")),
                ],
                []);

            await engine.DeployAsync(ws);
            await server.ReadReceivedTask.WaitAsync(TimeSpan.FromSeconds(4));
            await TestHarness.WaitUntilAsync(
                () => engine.GetNodeStatuses().GetValueOrDefault("deck") == "desk",
                failMessage: "Panel did not report confirmed 'desk' status.");

            await engine.PauseAsync();
            await server.CloseReceivedTask.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            Environment.SetEnvironmentVariable(tokenEnv, null);
        }
    }

    private static async Task TestCapAndDedupAsync()
    {
        const string tokenEnv = "NASEQMEN_TEST_PANEL_TOKEN_2";
        Environment.SetEnvironmentVariable(tokenEnv, "test-secret");
        await using var server = new MockPanelServer();
        await using var engine = CreatePanelEngine();
        try
        {
            var ws = TestHarness.Workspace(
                [
                    TestHarness.Node("deck", "naflexdeck.panel",
                        ("endpoint", $"ws://127.0.0.1:{server.Port}/ws"),
                        ("tokenEnv", tokenEnv),
                        ("deviceId", "naflexdeck-test"),
                        ("profiles", "studio,desk"),
                        ("maxNotifications", 25)),
                ],
                []);

            await engine.DeployAsync(ws);
            await TestHarness.WaitUntilAsync(
                () => engine.GetNodeStatuses().GetValueOrDefault("deck") == "desk",
                failMessage: "Panel did not reach connected 'desk' status.");

            var node = GetPanelNode(engine, "deck");

            var payload1 = BuildNotifications(120);
            var msg1 = new FlowMessage { Payload = payload1 };
            msg1.Properties["onlineSources"] = new[] { "codex", "antigravity" };
            await node.OnInputAsync("notifications", msg1, CancellationToken.None);

            // Second identical notifications + sources should be skipped completely.
            var msg2 = new FlowMessage { Payload = payload1 };
            msg2.Properties["onlineSources"] = new[] { "codex", "antigravity" };
            await node.OnInputAsync("notifications", msg2, CancellationToken.None);
            await node.OnInputAsync("sources", new FlowMessage { Payload = new[] { "codex", "antigravity" } }, CancellationToken.None);

            var writes = server.Commands.Where(c => c.Operation == PanelProtocol.Write && c.Channel == "notifications").ToArray();
            var sourceWrites = server.Commands.Where(c => c.Operation == PanelProtocol.Write && c.Channel == "sources").ToArray();

            Assert.Equal(3, writes.Length, "Expected 25 capped rows in 3 chunks (10+10+5)");
            Assert.True(writes.All(w => w.Total == 25), "Expected total=25 on capped notification chunks");
            Assert.Equal(1, sourceWrites.Length, "Expected duplicate sources push to be suppressed");
        }
        finally
        {
            Environment.SetEnvironmentVariable(tokenEnv, null);
        }
    }

    private static async Task TestOfflineAnd503Async()
    {
        const string tokenEnv = "NASEQMEN_TEST_PANEL_TOKEN_3";
        Environment.SetEnvironmentVariable(tokenEnv, "test-secret");
        await using var server = new MockPanelServer(return503: true);
        await using var engine = CreatePanelEngine();
        try
        {
            var ws = TestHarness.Workspace(
                [
                    TestHarness.Node("deck", "naflexdeck.panel",
                        ("endpoint", $"ws://127.0.0.1:{server.Port}/ws"),
                        ("tokenEnv", tokenEnv),
                        ("deviceId", "naflexdeck-test"),
                        ("profiles", "studio,desk")),
                    TestHarness.Node("errdbg", "basic.debug", ("active", true), ("label", "ERR")),
                ],
                [TestHarness.Edge("deck", "error", "errdbg", "in")]);

            await engine.DeployAsync(ws);
            await TestHarness.WaitUntilAsync(
                () => engine.GetNodeStatuses().GetValueOrDefault("deck") == "naflexdeck.busy",
                timeoutMs: 4000,
                failMessage: "Panel 503 response should map to 'naflexdeck.busy'.");

            var countBeforePassive = engine.GetDebugHistory().Count(e => e.NodeId == "errdbg");

            var node = GetPanelNode(engine, "deck");

            // Passive notifications & sources while offline must not spam error port.
            await node.OnInputAsync("notifications", new FlowMessage { Payload = BuildNotifications(5) }, CancellationToken.None);
            await node.OnInputAsync("sources", new FlowMessage { Payload = new[] { "codex" } }, CancellationToken.None);
            await Task.Delay(50);

            var countAfterPassive = engine.GetDebugHistory().Count(e => e.NodeId == "errdbg");
            Assert.Equal(countBeforePassive, countAfterPassive, "Passive notifications/sources offline must not emit naflexdeck.disconnected errors");

            // Explicit command while offline still emits naflexdeck.disconnected.
            await node.OnInputAsync("read", new FlowMessage(), CancellationToken.None);
            await TestHarness.WaitUntilAsync(
                () => engine.GetDebugHistory().Any(e => e.NodeId == "errdbg" && e.Payload?.ToString() == "naflexdeck.disconnected"),
                failMessage: "Explicit 'read' offline should still emit naflexdeck.disconnected.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(tokenEnv, null);
        }
    }
}
