// SPDX-License-Identifier: MIT
using System.Text.Json;
using System.Collections.Concurrent;
using System.IO;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Nodes.Antigravity;

internal sealed class AntigravityChatsNode : NodeBase
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _openedFromGraph = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _serial = new(1);
    private CancellationTokenSource? _lifetime;
    private Task? _poll;
    private ChatRow[]? _last;
    private string? _status;

    public override NodeTypeDescriptor Descriptor { get; } = new()
    {
        TypeId = "antigravity.chats",
        DisplayName = "Antigravity Chats",
        Category = "Notifications",
        Description = "Reads the status of recent Google Antigravity conversations.",
        Color = "#4c5e83",
        Inputs =
        [
            new() { Id = "read", Label = "Read", Direction = PortDirection.Input, DataType = PortDataType.Event },
            new() { Id = "open", Label = "Open", Direction = PortDirection.Input, DataType = PortDataType.String },
        ],
        Outputs =
        [
            new() { Id = "notifications", Label = "Notifications", Direction = PortDirection.Output, DataType = PortDataType.Object },
        ],
    };

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _lifetime.Token;
        _poll = Task.Run(() => PollAsync(token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_lifetime is null) return;
        try
        {
            await _lifetime.CancelAsync().ConfigureAwait(false);
            await _poll!.ConfigureAwait(false);
        }
        finally
        {
            _lifetime.Dispose();
            _lifetime = null;
            _poll = null;
        }
    }

    public override async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    public override async Task OnInputAsync(string port, FlowMessage message, CancellationToken cancellationToken)
    {
        if (port == "read")
        {
            await RefreshAsync(message, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (port != "open" ||
            (message.Properties.TryGetValue("chatSource", out var source) && source is not "antigravity"))
            return;

        var id = message.PayloadAsString();
        var target = await Task.Run(
            () => AntigravityDesktopSource.Read(cancellationToken).FirstOrDefault(row => row.Id == id), cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidOperationException("antigravity.notification_unavailable");
        await Task.Run(() => AntigravityWindow.Open(target.ConversationId, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

        for (var attempt = 0; attempt < 20; attempt++)
        {
            var viewed = AntigravityDesktopSource.ReadViewed(target.ConversationId);
            if (viewed.HasValue && viewed != target.Viewed)
            {
                _openedFromGraph[target.Id] = viewed.Value;
                break;
            }
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
        await RefreshAsync(message, cancellationToken).ConfigureAwait(false);
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            do
            {
                try
                {
                    await RefreshAsync(null, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (IsSourceError(exception))
                {
                    ReportStatus("antigravity.source_unavailable");
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task RefreshAsync(FlowMessage? request, CancellationToken cancellationToken)
    {
        Task delivery = Task.CompletedTask;
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var rows = await Task.Run(() => Project(AntigravityDesktopSource.Read(cancellationToken), _openedFromGraph), cancellationToken)
                .ConfigureAwait(false);
            ReportStatus("antigravity.source_connected");
            if (request is not null || (_last is not null && !_last.SequenceEqual(rows)))
            {
                var outgoing = (request ?? new FlowMessage()).WithPayload(ChatRow.Serialize(rows));
                outgoing.Properties["chatSource"] = "antigravity";
                delivery = EmitAsync("notifications", outgoing, cancellationToken);
            }
            _last = rows;
        }
        catch (Exception exception) when (IsSourceError(exception))
        {
            ReportStatus("antigravity.source_unavailable");
            throw;
        }
        finally
        {
            _serial.Release();
        }
        await delivery.ConfigureAwait(false);
    }

    internal static ChatRow[] Project(IEnumerable<AntigravityConversation> rows,
        IReadOnlyDictionary<string, DateTimeOffset>? openedFromGraph = null) =>
        ChatDisplayOrder.Sort(rows.Select(row => new ChatRow(row.Id, AntigravityDesktopSource.DisplayTitle(row.Title),
            row.State, "antigravity", openedFromGraph?.TryGetValue(row.Id, out var opened) == true ? opened : null)),
            row => row.State, row => row.OpenedAt);

    internal static bool IsSourceError(Exception error) =>
        error is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException;

    private void ReportStatus(string status)
    {
        if (Interlocked.Exchange(ref _status, status) != status)
            Context.ReportStatus(status);
    }
}
