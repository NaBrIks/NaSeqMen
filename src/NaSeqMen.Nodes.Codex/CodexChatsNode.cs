// SPDX-License-Identifier: MIT
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;

namespace NaSeqMen.Nodes.Codex;

internal sealed class CodexChatsNode(CodexInbox inbox) : NodeBase
{
    private readonly SemaphoreSlim _refresh = new(1);
    private CancellationTokenSource? _lifetime;
    private Task? _poll;
    private ChatNotification[]? _last;
    private string? _status;

    public override NodeTypeDescriptor Descriptor { get; } = new()
    {
        TypeId = "codex.chats",
        DisplayName = "Codex Chats",
        Category = "Codex",
        Color = "#375650",
        Description = "Shows active and recent Codex Desktop chats and opens a selected notification.",
        Inputs =
        [
            new() { Id = "open", Label = "Open", Direction = PortDirection.Input, DataType = PortDataType.String },
            new() { Id = "read", Label = "Read", Direction = PortDirection.Input, DataType = PortDataType.Event }
        ],
        Outputs =
        [
            new() { Id = "notifications", Label = "Notifications", Direction = PortDirection.Output, DataType = PortDataType.Object }
        ]
    };

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _last = null;
        _status = null;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _lifetime.Token;
        _poll = Task.Run(() => PollAsync(token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_lifetime is null)
            return;

        await _lifetime.CancelAsync().ConfigureAwait(false);
        try
        {
            if (_poll is not null)
                await _poll.ConfigureAwait(false);
        }
        finally
        {
            _lifetime.Dispose();
            _lifetime = null;
            _poll = null;
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);

    }

    public override async Task OnInputAsync(string inputPortId, FlowMessage message, CancellationToken cancellationToken)
    {
        if (inputPortId == "read")
        {
            await RefreshAsync(message, null, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (inputPortId != "open")
            return;

        if (message.Properties.TryGetValue("chatSource", out var source) && source is not "codex")
            return;

        var id = message.Payload switch
        {
            string value => value,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            _ => null
        };
        if (id is null || id.Length != 64)
            throw new InvalidDataException("codex.invalid_notification_id");

        await RefreshAsync(message, id, cancellationToken).ConfigureAwait(false);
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
                    await RefreshAsync(null, null, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (IsSourceError(error))
                {
                    ReportStatus("codex.source_unavailable");
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task RefreshAsync(FlowMessage? request, string? openId, CancellationToken cancellationToken)
    {
        Task delivery = Task.CompletedTask;
        await _refresh.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var rows = await Task.Run(() => inbox.Snapshot(openId, cancellationToken), cancellationToken).ConfigureAwait(false);
            ReportStatus("codex.source_connected");
            var publish = request != null || openId != null || (_last != null && !_last.SequenceEqual(rows));
            _last = rows;
            if (publish)
            {
                var payload = JsonSerializer.SerializeToElement(rows.Select(row => new
                {
                    id = row.Id, title = row.Title, state = row.State, source = "codex", openedAt = row.OpenedAt,
                    model = row.Model, reasoningEffort = row.ReasoningEffort
                }));
                var outgoing = (request ?? new FlowMessage()).WithPayload(payload);
                outgoing.Properties["chatSource"] = "codex";
                delivery = EmitAsync("notifications", outgoing, cancellationToken);
            }
        }
        catch (Exception error) when (IsSourceError(error))
        {
            ReportStatus("codex.source_unavailable");
            throw;
        }
        finally
        {
            _refresh.Release();
        }

        await delivery.ConfigureAwait(false);
    }

    internal static bool IsSourceError(Exception error) =>
        error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException
            or DllNotFoundException or EntryPointNotFoundException;

    private void ReportStatus(string status)
    {
        if (Interlocked.Exchange(ref _status, status) != status)
            Context.ReportStatus(status);
    }
}
