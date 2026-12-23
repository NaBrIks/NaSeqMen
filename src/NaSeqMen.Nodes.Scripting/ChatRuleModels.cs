// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;

namespace NaSeqMen.Nodes.Scripting;

public sealed record ChatFactSnapshot(
    string Id,
    string NativeId,
    string Source,
    string RawTitle,
    string RawStatus,
    bool HasBackgroundActivity = false,
    bool IsKilled = false,
    bool AwaitingAnswer = false,
    bool? DesktopUnread = null,
    bool SameTurnAsReceipt = false,
    bool PreviousRead = false,
    bool PreviousOpened = false,
    bool? PreviousDesktopUnread = null,
    DateTimeOffset? UpdatedAt = null,
    DateTimeOffset? TurnCompletedAt = null,
    DateTimeOffset? LastUserInputAt = null,
    DateTimeOffset? ViewedInAppAt = null,
    DateTimeOffset? OpenedFromPanelAt = null,
    DateTimeOffset? NowUtc = null,
    string WorkspaceName = "",
    string WorkspacePath = "",
    string GitBranch = "",
    string Model = "",
    string ReasoningEffort = "",
    int StepCount = 0,
    long TokensUsed = 0,
    bool IsPinned = false,
    bool IsSubagent = false);

public sealed record ChatWireRow(
    string Id,
    string Title,
    string State,
    string Source,
    DateTimeOffset? OpenedAt = null,
    string Model = "",
    string ReasoningEffort = "",
    string Context = "",
    string Detail = "",
    int Priority = 0);

public sealed class ChatRowDraft
{
    public bool Hidden { get; set; }
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string State { get; set; } = "ready";
    public string Source { get; set; } = "";
    public string Model { get; set; } = "";
    public string ReasoningEffort { get; set; } = "";
    public string Context { get; set; } = "";
    public string Detail { get; set; } = "";
    public DateTimeOffset? OpenedAt { get; set; }
    public int Priority { get; set; }

    public ChatWireRow ToWireRow()
    {
        var normalizedState = State is "attention" or "working" or "ready" or "read" ? State : "attention";
        return new ChatWireRow(
            Id: ClampUtf8(Id, 96),
            Title: FallbackTitle(ClampUtf8(Title, 96)),
            State: normalizedState,
            Source: ClampUtf8(Source, 32),
            OpenedAt: OpenedAt,
            Model: ClampUtf8(Model, 48),
            ReasoningEffort: ClampUtf8(ReasoningEffort, 16),
            Context: ClampUtf8(Context, 64),
            Detail: ClampUtf8(Detail, 32),
            Priority: Priority);
    }

    private static string FallbackTitle(string value)
        => string.IsNullOrWhiteSpace(value) ? "(untitled)" : value;

    public static string ClampUtf8(string? input, int maxBytes)
    {
        if (string.IsNullOrEmpty(input) || maxBytes <= 0)
            return "";

        var sb = new StringBuilder(Math.Min(input.Length, maxBytes));
        var bytes = 0;
        foreach (var rune in input.EnumerateRunes())
        {
            var normalized = Rune.IsControl(rune) ? new Rune(' ') : rune;
            if (bytes + normalized.Utf8SequenceLength > maxBytes)
                break;

            sb.Append(normalized.ToString());
            bytes += normalized.Utf8SequenceLength;
        }
        return sb.ToString().Trim();
    }
}

public interface IScriptBehavior<in TSelf>
{
    void BindFrom(TSelf source);
    void Evaluate();
}

/// <summary>
/// Unity-style base class for chat source rule scripts.
/// Subclass <see cref="AntigravityChatBehavior"/> or <see cref="CodexChatBehavior"/> and override <see cref="Evaluate"/>.
/// </summary>
public abstract class ChatRuleBehavior
{
    public ChatFactSnapshot Chat { get; private set; } = new("", "", "", "", "");
    public ChatRowDraft Row { get; private set; } = new();
    public Dictionary<string, object?> State { get; private set; } = new(StringComparer.Ordinal);

    // Baked-in read-only source facts
    public string Id => Chat.Id;
    public string NativeId => Chat.NativeId;
    public string Source => Chat.Source;
    public string RawTitle => Chat.RawTitle;
    public string Workspace => Chat.WorkspaceName;
    public string WorkspacePath => Chat.WorkspacePath;
    public DateTimeOffset? UpdatedAt => Chat.UpdatedAt;
    public DateTimeOffset? ViewedInAppAt => Chat.ViewedInAppAt;
    public DateTimeOffset? OpenedFromPanelAt => Chat.OpenedFromPanelAt;
    public DateTimeOffset NowUtc => Chat.NowUtc ?? DateTimeOffset.UtcNow;
    public bool IsPinned => Chat.IsPinned;
    public bool IsSubagent => Chat.IsSubagent;

    // Baked-in mutable output fields
    public string Title
    {
        get => Row.Title;
        set => Row.Title = value ?? "";
    }

    public string ChatState
    {
        get => Row.State;
        set => Row.State = value ?? "attention";
    }

    public string ContextText
    {
        get => Row.Context;
        set => Row.Context = value ?? "";
    }

    public string DetailText
    {
        get => Row.Detail;
        set => Row.Detail = value ?? "";
    }

    public string ModelText
    {
        get => Row.Model;
        set => Row.Model = value ?? "";
    }

    public string ReasoningEffortText
    {
        get => Row.ReasoningEffort;
        set => Row.ReasoningEffort = value ?? "";
    }

    public DateTimeOffset? OpenedAt
    {
        get => Row.OpenedAt;
        set => Row.OpenedAt = value;
    }

    public int Priority
    {
        get => Row.Priority;
        set => Row.Priority = value;
    }

    protected void BindCore(ChatFactSnapshot chat, ChatRowDraft row, Dictionary<string, object?> state)
    {
        Chat = chat;
        Row = row;
        State = state;
    }

    public void Hide() => Row.Hidden = true;

    public DateTimeOffset? MaxTime(DateTimeOffset? a, DateTimeOffset? b)
        => (a, b) switch
        {
            (not null, not null) => a.Value >= b.Value ? a : b,
            (not null, null) => a,
            (null, not null) => b,
            _ => null,
        };

    public string Age(DateTimeOffset? timestamp)
        => FormatAge(timestamp, NowUtc);

    public string JoinParts(params string?[] parts)
        => JoinPartsStatic(parts);

    public static string FormatAge(DateTimeOffset? timestamp, DateTimeOffset nowUtc)
    {
        if (!timestamp.HasValue)
            return "";

        var delta = nowUtc - timestamp.Value;
        if (delta < TimeSpan.Zero)
            delta = TimeSpan.Zero;

        if (delta.TotalSeconds < 60)
            return "now";
        if (delta.TotalMinutes < 60)
            return $"{(int)delta.TotalMinutes}m";
        if (delta.TotalHours < 48)
            return $"{(int)delta.TotalHours}h";

        return $"{(int)delta.TotalDays}d";
    }

    public static string JoinPartsStatic(params string?[] parts)
        => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

    public virtual void Evaluate()
    {
    }
}

public class AntigravityChatBehavior : ChatRuleBehavior, IScriptBehavior<AntigravityChatBehavior>
{
    public AntigravityChatBehavior Self => this;

    public string Status => Chat.RawStatus;
    public bool NotFullyIdle => Chat.HasBackgroundActivity;
    public bool IsKilled => Chat.IsKilled;
    public int StepCount => Chat.StepCount;
    public bool PlanExecute => string.Equals(Chat.ReasoningEffort, "plan", StringComparison.OrdinalIgnoreCase);
    public DateTimeOffset? LastUserInputAt => Chat.LastUserInputAt;

    public void Initialize(ChatFactSnapshot chat, ChatRowDraft row, Dictionary<string, object?> state)
        => BindCore(chat, row, state);

    public void BindFrom(AntigravityChatBehavior source)
        => BindCore(source.Chat, source.Row, source.State);
}

public class CodexChatBehavior : ChatRuleBehavior, IScriptBehavior<CodexChatBehavior>
{
    public CodexChatBehavior Self => this;

    public string TurnStatus => Chat.RawStatus;
    public bool AwaitingAnswer => Chat.AwaitingAnswer;
    public bool? DesktopUnread => Chat.DesktopUnread;
    public string GitBranch => Chat.GitBranch;
    public string Model => Chat.Model;
    public string ReasoningEffort => Chat.ReasoningEffort;
    public long TokensUsed => Chat.TokensUsed;
    public DateTimeOffset? TurnCompletedAt => Chat.TurnCompletedAt;
    public bool SameTurnAsReceipt => Chat.SameTurnAsReceipt;
    public bool PreviousRead => Chat.PreviousRead;
    public bool PreviousOpened => Chat.PreviousOpened;
    public bool? PreviousDesktopUnread => Chat.PreviousDesktopUnread;

    public void Initialize(ChatFactSnapshot chat, ChatRowDraft row, Dictionary<string, object?> state)
        => BindCore(chat, row, state);

    public void BindFrom(CodexChatBehavior source)
        => BindCore(source.Chat, source.Row, source.State);
}

public class ChatInboxBehavior : IScriptBehavior<ChatInboxBehavior>
{
    public ChatInboxBehavior Self => this;

    public List<ChatWireRow> Items { get; private set; } = [];
    public IReadOnlyList<string> OnlineSources { get; private set; } = [];
    public Dictionary<string, object?> State { get; private set; } = new(StringComparer.Ordinal);

    public void Initialize(List<ChatWireRow> items, IReadOnlyList<string> onlineSources, Dictionary<string, object?> state)
    {
        Items = items;
        OnlineSources = onlineSources;
        State = state;
    }

    public void BindFrom(ChatInboxBehavior source)
    {
        Items = source.Items;
        OnlineSources = source.OnlineSources;
        State = source.State;
    }

    public int StateRank(string? state) => state switch
    {
        "attention" => 0,
        "ready" => 1,
        "working" => 2,
        _ => 3,
    };

    public virtual void Evaluate()
    {
    }
}
