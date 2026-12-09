// SPDX-License-Identifier: MIT
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Nodes.Codex;
using NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Tests;

internal static class CodexReadTests
{
    public static async Task AcknowledgeTurn()
    {
        var path = Path.Combine(Path.GetTempPath(), $"naseqmen-codex-{Guid.NewGuid():N}.json");
        var a = new ChatNotification(new string('a', 64), "Same", "ready", Guid.NewGuid(), "turn-a", true);
        var b = new ChatNotification(new string('b', 64), "Same", "ready", Guid.NewGuid(), "turn-b", true);
        var initial = new[] { a, b };
        bool rejectLaunch = true;
        Guid? opened = null;
        var inbox = new CodexInbox(path, _ => initial.ToArray(), id =>
        {
            if (rejectLaunch) throw new System.ComponentModel.Win32Exception(31);
            opened = id;
        });
        try
        {
            await using var node = new CodexChatsNode(inbox);
            JsonElement last = default;
            await node.InitializeAsync(new NodeContext("source", "test", "Codex", new Dictionary<string, JsonElement>(),
                (_, port, msg, _) =>
                {
                    Assert.Equal("notifications", port);
                    last = (JsonElement)msg.Payload!;
                    return Task.CompletedTask;
                }, _ => { }, (_, _) => { }), default);
            var click = new FlowMessage { Payload = a.Id };
            await node.OnInputAsync("read", new FlowMessage(), default);
            Assert.Equal("ready", last[0].GetProperty("state").GetString());
            try
            {
                await node.OnInputAsync("open", click, default);
                throw new TestAssertionException("Failed launch was accepted");
            }
            catch (System.ComponentModel.Win32Exception) { }
            Assert.Equal("ready", inbox.Snapshot(null, default)[0].State, "Shell failure");
            rejectLaunch = false;
            await node.OnInputAsync("open", click, default);
            Assert.Equal(a.ThreadId, opened);
            Assert.Equal(b.Id, last[0].GetProperty("id").GetString(), "An unread completion stays above the opened chat");
            Assert.Equal(a.Id, last[1].GetProperty("id").GetString());
            Assert.Equal("read", last[1].GetProperty("state").GetString());
            await node.OnInputAsync("open", click, default);
            Assert.Equal("read", last[1].GetProperty("state").GetString(), "Reopening read row");
            var restarted = new CodexInbox(path, _ => initial.ToArray(), _ => throw new Exception("Unexpected opening"));
            Assert.Equal("read", restarted.Snapshot(null, default)[1].State, "Persistent receipt");
            initial[1] = b with { DesktopUnread = false };
            Assert.True(restarted.Snapshot(null, default).All(row => row.State == "read"), "Read in Desktop");
            initial[0] = a with { Id = new string('d', 64), TurnId = "final-green" };
            Assert.Equal(initial[0].Id, restarted.Snapshot(null, default)[0].Id, "Only remaining green row is first");
            await node.OnInputAsync("open", new FlowMessage { Payload = initial[0].Id }, default);
            Assert.Equal(initial[0].Id, last[0].GetProperty("id").GetString(), "Last open leads the read group");
            Assert.Equal(b.Id, last[1].GetProperty("id").GetString());
            Assert.Equal(initial[0].Id, restarted.Snapshot(null, default)[0].Id, "Most recent opening persisted");
            initial[0] = a with { Id = new string('c', 64), State = "working", TurnId = "next", DesktopUnread = false };
            Assert.Equal("working", restarted.Snapshot(null, default)[0].State);
            initial[0] = initial[0] with { State = "ready" };
            Assert.Equal("ready", restarted.Snapshot(null, default)[0].State, "New completion is unread");
            try
            {
                await node.OnInputAsync("open", click, default);
                throw new TestAssertionException("Superseded completion was opened");
            }
            catch (InvalidOperationException ex) when (ex.Message == "codex.notification_unavailable") { }
            Assert.Equal("ready", restarted.Snapshot(null, default)[0].State);
            initial[0] = initial[0] with { State = "working", AwaitingAnswer = true };
            var waitingId = initial[0].Id;
            await node.OnInputAsync("open", new FlowMessage { Payload = waitingId }, default);
            Assert.Equal("attention", restarted.Snapshot(null, default)[0].State, "Opening leaves the question active");
            initial[0] = initial[0] with { AwaitingAnswer = false };
            Assert.Equal("working", restarted.Snapshot(null, default)[0].State, "An answer restores the working state");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".tmp");
        }
    }

    public static Task PrioritizeAttentionAndCompletions()
    {
        var time = DateTimeOffset.UnixEpoch;
        var opened = new ChatNotification("opened", "Recently opened", "read", Guid.Empty, "", OpenedAt: time.AddSeconds(2));
        var previous = opened with { Id = "previous", OpenedAt = time.AddSeconds(1) };
        var ready = opened with { Id = "ready", State = "ready", OpenedAt = null };
        var attention = ready with { Id = "waiting", State = "attention" };
        var rows = ChatDisplayOrder.Sort([previous, ready, opened, attention], r => r.State, r => r.OpenedAt);
        Assert.Equal(attention.Id, rows[0].Id);
        Assert.Equal(ready.Id, rows[1].Id);
        Assert.Equal(opened.Id, rows[2].Id, "Recent chat leads only the read group");
        Assert.Equal(previous.Id, rows[3].Id);
        var unread = Enumerable.Range(0, 25).Select(i => ready with { Id = $"ready-{i}" });
        rows = ChatDisplayOrder.Sort(unread.Append(attention).Append(opened), r => r.State, r => r.OpenedAt);
        Assert.Equal(27, rows.Length);
        Assert.Equal(attention.Id, rows[0].Id);
        Assert.True(rows.Skip(1).Take(25).All(row => row.State == "ready"), "An opened chat does not displace unread completions");
        Assert.Equal(opened.Id, rows[^1].Id, "The opened row remains accessible below all unread chats");
        return Task.CompletedTask;
    }
}
