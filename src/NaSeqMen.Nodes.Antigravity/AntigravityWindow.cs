// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Windows.Automation;
using NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Nodes.Antigravity;

internal static class AntigravityWindow
{
    private const string ProcessName = "Antigravity";
    private static readonly PropertyCondition Links = new(AutomationElement.ControlTypeProperty, ControlType.Hyperlink);

    internal static void Open(Guid conversationId, CancellationToken cancellationToken)
    {
        using var app = FindWindow();
        if (app is null)
            throw new InvalidOperationException("antigravity.desktop_not_running");

        var hwnd = app.MainWindowHandle;
        if (DesktopForeground.ProcessId() != app.Id)
        {
            using var activation = Process.Start(new ProcessStartInfo(app.MainModule!.FileName) { UseShellExecute = true });
            DesktopForeground.ShowWindowAsync(hwnd, 9);
            DesktopForeground.BringForward(hwnd);
        }

        var document = WaitUntil(() =>
            DesktopForeground.ProcessId() == app.Id ? FindConversationDocument() : null, cancellationToken);
        if (document is null)
            throw new InvalidOperationException("antigravity.window_unavailable");

        var link = FindLink(document, conversationId);
        if (link is null)
            throw new InvalidOperationException("antigravity.conversation_not_visible");

        cancellationToken.ThrowIfCancellationRequested();
        if (DesktopForeground.ProcessId() != app.Id)
            throw new InvalidOperationException("antigravity.window_unavailable");

        link.Invoke();
        if (DesktopForeground.ProcessId() != app.Id) DesktopForeground.BringForward(hwnd);
    }

    private static Process? FindWindow()
    {
        Process? selected = null;
        foreach (var process in Process.GetProcessesByName(ProcessName))
        {
            if (selected is null && process.MainWindowHandle != 0)
                selected = process;
            else
                process.Dispose();
        }
        return selected;
    }

    private static AutomationElement? FindConversationDocument()
    {
        for (var element = AutomationElement.FocusedElement; element is not null;
             element = TreeWalker.RawViewWalker.GetParent(element))
        {
            if (element.Current.ControlType == ControlType.Document)
                return element;
        }
        return null;
    }

    private static InvokePattern? FindLink(AutomationElement document, Guid id)
    {
        var expectedPath = $"/c/{id:D}";
        foreach (AutomationElement link in document.FindAll(TreeScope.Descendants, Links))
        {
            if (link.TryGetCurrentPattern(ValuePattern.Pattern, out var value) &&
                Uri.TryCreate(((ValuePattern)value).Current.Value, UriKind.Absolute, out var address) &&
                address.IsLoopback && address.Scheme is ("http" or "https") &&
                address.AbsolutePath.Equals(expectedPath, StringComparison.OrdinalIgnoreCase) &&
                link.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
                return (InvokePattern)invoke;
        }
        return null;
    }

    private static T? WaitUntil<T>(Func<T?> read, CancellationToken cancellationToken) where T : class
    {
        var timeout = Stopwatch.StartNew();
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (read() is { } value) return value;
            }
            catch (ElementNotAvailableException)
            {
                // Chromium can replace its accessibility tree while the window becomes active.
            }
        }
        while (!cancellationToken.WaitHandle.WaitOne(75) && timeout.Elapsed < TimeSpan.FromSeconds(4));
        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }
}
