// SPDX-License-Identifier: MIT
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NaSeqMen.Nodes.Conversations;
using NaSeqMen.Nodes.Scripting;

namespace NaSeqMen.Nodes.Codex;

internal sealed class CodexInbox(string path, Func<string?, CancellationToken, ChatNotification[]> source, Action<Guid> open)
{
    private sealed record Receipt(string Id, bool Working, bool Read, bool Opened, bool? DesktopUnread,
        DateTimeOffset? OpenedAt = null);
    private sealed record Journal(int Version, Dictionary<Guid, Receipt> Threads);
    private readonly string _mutexName = "Local\\NaSeqMen.Codex." + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));

    internal CodexInbox(string path, Func<CancellationToken, ChatNotification[]> source, Action<Guid> open)
        : this(path, (_, ct) => source(ct), open)
    {
    }

    internal static CodexInbox ForWorkspace()
    {
        var configured = Environment.GetEnvironmentVariable("NASEQMEN_CODEX_RECEIPTS");
        if (!string.IsNullOrWhiteSpace(configured) && !Path.IsPathFullyQualified(configured))
            throw new InvalidDataException("NASEQMEN_CODEX_RECEIPTS must be an absolute path.");
        var workspace = Environment.GetEnvironmentVariable("NASEQMEN_WORKSPACE");
        var directory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var path = string.IsNullOrWhiteSpace(workspace)
            ? Path.Combine(directory, "NaSeqMen", "Codex", (Environment.GetEnvironmentVariable("NASEQMEN_PORT") ?? "17980") + ".json")
            : Path.GetFullPath(workspace) + ".codex-read.json";
        return new CodexInbox(string.IsNullOrWhiteSpace(configured) ? path : configured,
            static (dir, ct) => CodexDesktopSource.Read(dir, ct),
            CodexDesktopWindow.Open);
    }

    internal ChatNotification[] Snapshot(string? openId, CancellationToken ct)
        => Snapshot(openId, null, ct);

    internal ChatNotification[] Snapshot(string? openId, string? dataDirectory, CancellationToken ct)
        => SnapshotWithRules(openId, dataDirectory, null, ct).Rows;

    internal (ChatNotification[] Rows, object[] LiveSamples) SnapshotWithRules(
        string? openId,
        string? dataDirectory,
        Func<ChatFactSnapshot, ChatRowDraft, bool>? ruleEvaluator,
        CancellationToken ct)
    {
        using var mutex = new Mutex(false, _mutexName);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException("codex.receipts_busy");
        }
        catch (AbandonedMutexException) { } // The previous writer exited. Its last atomic rename is authoritative.

        try
        {
            ct.ThrowIfCancellationRequested();
            var nowUtc = DateTimeOffset.UtcNow;
            var journal = Load();
            var rows = source(dataDirectory, ct);
            if (openId != null)
            {
                var target = rows.FirstOrDefault(row => row.Id == openId)
                    ?? throw new InvalidOperationException("codex.notification_unavailable");
                ct.ThrowIfCancellationRequested();
                open(target.ThreadId); // Shell refusal throws. A failed launch never acknowledges this turn.
            }

            bool dirty = false;
            var output = new List<ChatNotification>(rows.Length);
            var samples = new List<object>(Math.Min(5, rows.Length));

            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                journal.Threads.TryGetValue(row.ThreadId, out var previous);
                bool working = row.State == "working";
                bool sameCompletion = !working && previous is { Working: false } && previous.Id == row.Id;
                bool opened = !working && (openId == row.Id || (sameCompletion && previous!.Opened));

                var completionTime = row.TurnCompletedAt ?? row.RecencyAt;
                bool settledInDesktop = !working &&
                                        row.DesktopUnread == false &&
                                        completionTime.HasValue &&
                                        (nowUtc - completionTime.Value) >= TimeSpan.FromSeconds(5);

                // An existing desktop read mark may seed an unseen thread. A new turn in a known thread
                // stays ready briefly unless Desktop confirms no unread state after the grace window or transitions unread->read.
                bool read = !working && previous == null && row.DesktopUnread == false;
                if (sameCompletion)
                {
                    read = previous!.Read;
                    if (settledInDesktop)
                        read = true;
                    else if (row.DesktopUnread.HasValue && previous.DesktopUnread != row.DesktopUnread)
                        read = !row.DesktopUnread.Value;
                }
                else if (settledInDesktop)
                {
                    read = true;
                }

                read |= opened;
                var openedAt = openId == row.Id ? nowUtc : previous?.OpenedAt;
                var receipt = new Receipt(row.Id, working, read, opened, row.DesktopUnread, openedAt);
                if (receipt != previous)
                {
                    journal.Threads[row.ThreadId] = receipt;
                    dirty = true;
                }

                var effectiveState = row.AwaitingAnswer ? "attention" : receipt.Read ? "read" : row.State;
                var effectiveOpenedAt = effectiveState == "read"
                    ? (openedAt, completionTime) switch
                    {
                        (not null, not null) => openedAt > completionTime ? openedAt : completionTime,
                        (not null, null) => openedAt,
                        (null, not null) => completionTime,
                        _ => null,
                    }
                    : openedAt;

                var fact = new ChatFactSnapshot(
                    Id: row.Id,
                    NativeId: row.ThreadId.ToString("D"),
                    Source: "codex",
                    RawTitle: row.Title,
                    RawStatus: string.IsNullOrEmpty(row.RawStatus) ? row.State : row.RawStatus,
                    AwaitingAnswer: row.AwaitingAnswer,
                    DesktopUnread: row.DesktopUnread,
                    SameTurnAsReceipt: sameCompletion,
                    PreviousRead: receipt.Read,
                    PreviousOpened: receipt.Opened,
                    PreviousDesktopUnread: previous?.DesktopUnread,
                    UpdatedAt: row.RecencyAt,
                    TurnCompletedAt: row.TurnCompletedAt,
                    OpenedFromPanelAt: effectiveOpenedAt,
                    NowUtc: nowUtc,
                    WorkspaceName: row.WorkspaceName,
                    WorkspacePath: row.WorkspacePath,
                    GitBranch: row.GitBranch,
                    Model: row.Model,
                    ReasoningEffort: row.ReasoningEffort,
                    TokensUsed: row.TokensUsed,
                    IsPinned: row.IsPinned);

                var draft = new ChatRowDraft
                {
                    Id = row.Id,
                    Title = row.Title,
                    State = effectiveState,
                    Source = "codex",
                    Model = row.Model,
                    ReasoningEffort = row.ReasoningEffort,
                    Context = row.Context,
                    Detail = row.Detail,
                    OpenedAt = effectiveOpenedAt,
                    Priority = row.Priority,
                };

                if (ruleEvaluator is not null)
                    ruleEvaluator(fact, draft);

                if (!draft.Hidden)
                {
                    var wire = draft.ToWireRow();
                    output.Add(row with
                    {
                        Title = wire.Title,
                        State = wire.State,
                        OpenedAt = wire.OpenedAt,
                        Model = wire.Model,
                        ReasoningEffort = wire.ReasoningEffort,
                        Context = wire.Context,
                        Detail = wire.Detail,
                        Priority = wire.Priority,
                    });
                }

                if (samples.Count < 5)
                {
                    samples.Add(new
                    {
                        label = $"{fact.RawTitle} ({(draft.Hidden ? "hidden" : draft.State)})",
                        fields = new Dictionary<string, object?>
                        {
                            ["Title"] = fact.RawTitle,
                            ["TurnStatus"] = fact.RawStatus,
                            ["AwaitingAnswer"] = fact.AwaitingAnswer,
                            ["DesktopUnread"] = fact.DesktopUnread,
                            ["Workspace"] = fact.WorkspaceName,
                            ["GitBranch"] = fact.GitBranch,
                            ["Model"] = fact.Model,
                            ["ReasoningEffort"] = fact.ReasoningEffort,
                            ["IsPinned"] = fact.IsPinned,
                            ["TurnCompletedAt"] = fact.TurnCompletedAt?.ToString("u") ?? "",
                            ["UpdatedAt"] = fact.UpdatedAt?.ToString("u") ?? "",
                            ["OpenedFromPanelAt"] = fact.OpenedFromPanelAt?.ToString("u") ?? "",
                            ["→ ChatState"] = draft.Hidden ? "hidden" : draft.State,
                            ["→ ContextText"] = draft.Context,
                            ["→ DetailText"] = draft.Detail,
                        },
                    });
                }
            }
            if (dirty) Save(journal);
            var sorted = ChatDisplayOrder.Sort(output, row => row.State, row => row.OpenedAt);
            return (sorted, samples.ToArray());
        }
        finally { mutex.ReleaseMutex(); }
    }

    private Journal Load()
    {
        try
        {
            using var file = File.OpenRead(path);
            var journal = JsonSerializer.Deserialize<Journal>(file);
            return journal is { Version: 1, Threads: not null } ? journal : throw new InvalidDataException("codex.invalid_receipts");
        }
        catch (FileNotFoundException) { return new Journal(1, []); }
        catch (DirectoryNotFoundException) { return new Journal(1, []); }
    }

    private void Save(Journal journal)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, journal);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}
