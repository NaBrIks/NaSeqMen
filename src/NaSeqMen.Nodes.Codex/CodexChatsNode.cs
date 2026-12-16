// SPDX-License-Identifier: MIT
using System.IO;
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Nodes.Conversations;
using NaSeqMen.Nodes.Scripting;

namespace NaSeqMen.Nodes.Codex;

internal sealed class CodexChatsNode : NodeBase
{
    internal const string DefaultRulesScript = """
        public class CodexRules : CodexChatBehavior
        {
            public override void Evaluate()
            {
                if (AwaitingAnswer)
                {
                    ChatState = "attention";
                }
                else if (TurnStatus == "inProgress")
                {
                    ChatState = "working";
                }
                else if (TurnStatus is "failed" or "interrupted")
                {
                    ChatState = PreviousOpened || PreviousRead ? "read" : "attention";
                }
                else if (PreviousRead || PreviousOpened)
                {
                    ChatState = "read";
                    OpenedAt = MaxTime(OpenedFromPanelAt, TurnCompletedAt ?? UpdatedAt);
                }
                else
                {
                    ChatState = "ready";
                }

                ContextText = JoinParts(Workspace, GitBranch);
                DetailText = JoinParts(
                    IsPinned ? "★" : null,
                    TurnStatus == "interrupted" ? "stop" : TurnStatus == "failed" ? "err" : null,
                    Age(TurnCompletedAt ?? UpdatedAt));
            }
        }
        """;

    private static readonly Func<DesktopAppPresence> AlwaysOnlineFallback =
        static () => new DesktopAppPresence(true, 1, 1, null, null);

    private readonly CodexInbox _inbox;
    private readonly Func<DesktopAppPresence> _probe;
    private readonly SemaphoreSlim _refresh = new(1);
    private readonly ScriptRuleEngine<CodexChatBehavior> _ruleEngine = new(DefaultRulesScript);
    private readonly Dictionary<string, object?> _scriptState = new(StringComparer.Ordinal);
    private CancellationTokenSource? _lifetime;
    private Task? _poll;
    private ChatNotification[]? _last;
    private string? _status;
    private string? _cachedDataDir;
    private string? _lastDataDir;
    private bool? _lastOnline;
    private int _lastPid;
    private nint _lastHwnd;

    internal CodexChatsNode(CodexInbox inbox, Func<DesktopAppPresence>? probe = null)
    {
        _inbox = inbox;
        _probe = probe ?? AlwaysOnlineFallback;
    }

    public override bool SupportsHotReload => true;

    public override NodeTypeDescriptor Descriptor { get; } = new()
    {
        TypeId = "codex.chats",
        DisplayName = "Codex Chats",
        Category = "Codex",
        Color = "#375650",
        Description = "Shows active and recent Codex Desktop chats and opens a selected notification.",
        SupportsManualTrigger = true,
        Inputs =
        [
            new() { Id = "open", Label = "Open", Direction = PortDirection.Input, DataType = PortDataType.String },
            new() { Id = "read", Label = "Read", Direction = PortDirection.Input, DataType = PortDataType.Event }
        ],
        Outputs =
        [
            new() { Id = "notifications", Label = "Notifications", Direction = PortDirection.Output, DataType = PortDataType.Object }
        ],
        Parameters =
        [
            new()
            {
                Key = "dataDirectory",
                Label = "Data Directory",
                Kind = ParameterKind.String,
                DefaultValue = "",
                Placeholder = "Auto (process / CODEX_HOME / .codex)",
                Inline = false,
                Description = "Optional override for the Codex data folder. Leave empty for automatic process-based detection.",
            },
            new()
            {
                Key = "hideWhenOffline",
                Label = "Hide chats when app is closed",
                Kind = ParameterKind.Boolean,
                DefaultValue = true,
                Inline = true,
                Description = "Clear emitted chats while Codex Desktop has no live window, and reload automatically when it starts or updates.",
            },
            new()
            {
                Key = "rulesScript",
                Label = "Classification Rules (C#)",
                Kind = ParameterKind.Multiline,
                DefaultValue = DefaultRulesScript,
                Inline = false,
                Description = "Unity-style class inheriting CodexChatBehavior to classify states, project/branch context, and badges without rebuild.",
            },
        ],
    };

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _last = null;
        _status = null;
        _lastOnline = null;
        _lastPid = 0;
        _lastHwnd = 0;
        _lastDataDir = null;
        _scriptState.Clear();
        _ruleEngine.TryUpdateScript(GetString("rulesScript", DefaultRulesScript), out _, cancellationToken);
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

    public override async Task OnParametersUpdatedAsync(CancellationToken cancellationToken)
    {
        var compiled = _ruleEngine.TryUpdateScript(GetString("rulesScript", DefaultRulesScript), out var compileError, cancellationToken);
        if (!compiled)
        {
            ReportStatus("codex.rules_compile_error");
            PublishWidgetState(new
            {
                online = _lastOnline ?? false,
                processId = _lastPid,
                dataDirectory = _lastDataDir,
                baseClass = nameof(CodexChatBehavior),
                compileError,
            });
            return;
        }

        try
        {
            await RefreshAsync(new FlowMessage { Topic = "hot-reload" }, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (IsSourceError(error) || error is SqliteSchemaException)
        {
            // Keep last state if Codex DB is temporarily unavailable.
        }
    }

    public override Task OnManualTriggerAsync(FlowMessage? message, CancellationToken cancellationToken)
        => RefreshAsync(message ?? new FlowMessage { Topic = "manual" }, null, cancellationToken);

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
                catch (SqliteSchemaException)
                {
                    ReportStatus("codex.schema_unsupported");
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
            var presence = _probe();
            var dataDir = ResolveDataDir(presence);
            var hideWhenOffline = GetBool("hideWhenOffline", true);

            if (!presence.IsOnline && hideWhenOffline && openId is null)
            {
                ReportStatus("codex.app_offline");
                PublishWidgetState(new
                {
                    online = false,
                    dataDirectory = dataDir,
                    baseClass = nameof(CodexChatBehavior),
                    compileError = _ruleEngine.LastCompileError,
                });

                var shouldEmitOffline = request is not null || _lastOnline != false || (_last is { Length: > 0 });
                _last = [];
                _lastOnline = false;
                _lastPid = 0;
                _lastHwnd = 0;
                _lastDataDir = dataDir;

                if (shouldEmitOffline)
                {
                    var emptyPayload = JsonSerializer.SerializeToElement(Array.Empty<object>());
                    var outgoing = (request ?? new FlowMessage()).WithPayload(emptyPayload);
                    outgoing.Properties["chatSource"] = "codex";
                    outgoing.Properties["sourceOnline"] = false;
                    delivery = EmitAsync("notifications", outgoing, cancellationToken);
                }
            }
            else
            {
                var restarted = presence.IsOnline &&
                                (_lastOnline != true ||
                                 presence.ProcessId != _lastPid ||
                                 presence.WindowHandle != _lastHwnd ||
                                 !string.Equals(_lastDataDir, dataDir, StringComparison.OrdinalIgnoreCase));

                ChatNotification[] rows;
                object[] liveSamples;
                var behavior = new CodexChatBehavior();
                try
                {
                    (rows, liveSamples) = await Task.Run(() => _inbox.SnapshotWithRules(
                        openId,
                        dataDir,
                        (fact, draft) =>
                        {
                            behavior.Initialize(fact, draft, _scriptState);
                            try
                            {
                                _ruleEngine.EvaluateAsync(behavior, cancellationToken).GetAwaiter().GetResult();
                            }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch
                            {
                                // Keep draft defaults if user script throws at runtime.
                            }
                            return !draft.Hidden;
                        },
                        cancellationToken), cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (SqliteSchemaException) when (openId is null)
                {
                    ReportStatus("codex.schema_unsupported");
                    PublishWidgetState(new
                    {
                        online = presence.IsOnline,
                        schemaUnsupported = true,
                        dataDirectory = dataDir,
                        baseClass = nameof(CodexChatBehavior),
                        compileError = _ruleEngine.LastCompileError,
                    });
                    if (request is not null || _last is { Length: > 0 })
                    {
                        var emptyPayload = JsonSerializer.SerializeToElement(Array.Empty<object>());
                        var empty = (request ?? new FlowMessage()).WithPayload(emptyPayload);
                        empty.Properties["chatSource"] = "codex";
                        empty.Properties["sourceOnline"] = false;
                        _last = [];
                        _lastOnline = false;
                        delivery = EmitAsync("notifications", empty, cancellationToken);
                    }
                    else
                    {
                        _last = [];
                    }
                    goto Deliver;
                }

                ReportStatus(_ruleEngine.LastCompileError is not null
                    ? "codex.rules_compile_error"
                    : presence.IsOnline ? "codex.source_connected" : "codex.app_offline");
                PublishWidgetState(new
                {
                    online = presence.IsOnline,
                    processId = presence.ProcessId,
                    dataDirectory = dataDir,
                    baseClass = nameof(CodexChatBehavior),
                    compileError = _ruleEngine.LastCompileError,
                    liveSamples,
                });

                var publish = request is not null ||
                              openId is not null ||
                              restarted ||
                              _last is null ||
                              !_last.SequenceEqual(rows) ||
                              _lastOnline != presence.IsOnline;

                _last = rows;
                _lastOnline = presence.IsOnline;
                _lastPid = presence.ProcessId;
                _lastHwnd = presence.WindowHandle;
                _lastDataDir = dataDir;

                if (publish)
                {
                    var payload = JsonSerializer.SerializeToElement(rows.Select(row => new
                    {
                        id = row.Id,
                        title = row.Title,
                        state = row.State,
                        source = "codex",
                        openedAt = row.OpenedAt,
                        model = row.Model,
                        reasoningEffort = row.ReasoningEffort,
                        context = row.Context,
                        detail = row.Detail,
                        priority = row.Priority,
                    }));
                    var outgoing = (request ?? new FlowMessage()).WithPayload(payload);
                    outgoing.Properties["chatSource"] = "codex";
                    outgoing.Properties["sourceOnline"] = presence.IsOnline;
                    delivery = EmitAsync("notifications", outgoing, cancellationToken);
                }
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

    Deliver:
        await delivery.ConfigureAwait(false);
    }

    private string ResolveDataDir(DesktopAppPresence presence)
        => DesktopProcessProbe.ResolveDataDirectory(
            GetString("dataDirectory"),
            presence.DiscoveredDataDir,
            ref _cachedDataDir,
            "CODEX_HOME",
            ".codex");

    internal static bool IsSourceError(Exception error) =>
        error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException
            or DllNotFoundException or EntryPointNotFoundException;

    private void ReportStatus(string status)
    {
        if (Interlocked.Exchange(ref _status, status) != status)
            Context.ReportStatus(status);
    }
}
