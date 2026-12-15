// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Nodes.Antigravity;

internal static class AntigravityWindow
{
    private const string ProcessName = "Antigravity";
    private const string ElectronWindowClass = "Chrome_WidgetWin_1";
    private static readonly PropertyCondition Links = new(AutomationElement.ControlTypeProperty, ControlType.Hyperlink);

    internal static DesktopAppPresence ProbePresence()
    {
        var all = Process.GetProcessesByName(ProcessName);
        var sessionProcs = new List<Process>(all.Length);
        try
        {
            var pids = new HashSet<int>();
            Process? main = null;
            nint mainHwnd = 0;
            foreach (var proc in all)
            {
                if (!DesktopProcessProbe.IsSameSessionAndUser(proc))
                {
                    proc.Dispose();
                    continue;
                }

                sessionProcs.Add(proc);
                pids.Add(proc.Id);
                if (main is null && proc.MainWindowHandle != 0)
                {
                    main = proc;
                    mainHwnd = proc.MainWindowHandle;
                }
            }

            if (mainHwnd == 0 && pids.Count > 0)
            {
                var visible = EnumerateTopWindows(pids);
                if (visible.Count > 0)
                {
                    mainHwnd = visible[0].Handle;
                    main = sessionProcs.FirstOrDefault(p => p.Id == visible[0].Pid);
                }
            }

            if (main is null || mainHwnd == 0)
            {
                var discoveredOffline = DesktopProcessProbe.DiscoverAntigravityDataDir(sessionProcs);
                return new DesktopAppPresence(false, 0, 0, null, discoveredOffline);
            }

            var exePath = DesktopProcessProbe.TryGetExecutablePath(main);
            var discovered = DesktopProcessProbe.DiscoverAntigravityDataDir(sessionProcs);
            return new DesktopAppPresence(true, main.Id, mainHwnd, exePath, discovered);
        }
        finally
        {
            foreach (var proc in sessionProcs)
                proc.Dispose();
        }
    }

    internal static void Open(Guid conversationId, CancellationToken cancellationToken)
    {
        var candidates = FindCandidateWindows();
        if (candidates.Count == 0)
            throw new InvalidOperationException("antigravity.desktop_not_running");

        var target = candidates[0];
        foreach (var candidate in candidates)
        {
            if (TryFindLink(candidate.Handle, conversationId) is not null)
            {
                target = candidate;
                break;
            }
        }

        if (DesktopForeground.ProcessId() != target.ProcessId)
            DesktopForeground.BringForward(target.Handle);

        var match = WaitUntil(() =>
        {
            foreach (var candidate in candidates)
            {
                if (TryFindLink(candidate.Handle, conversationId) is { } invoke)
                    return new MatchedLink(candidate.Handle, candidate.ProcessId, invoke);
            }
            return null;
        }, cancellationToken, TimeSpan.FromMilliseconds(2500));

        if (match is null)
            return;

        cancellationToken.ThrowIfCancellationRequested();
        if (DesktopForeground.ProcessId() != match.ProcessId)
            DesktopForeground.BringForward(match.Handle);

        match.Link.Invoke();
        if (DesktopForeground.ProcessId() != match.ProcessId)
            DesktopForeground.BringForward(match.Handle);
    }

    private sealed record MatchedLink(nint Handle, int ProcessId, InvokePattern Link);

    private static List<(nint Handle, int ProcessId)> FindCandidateWindows()
    {
        var pids = new HashSet<int>();
        foreach (var proc in Process.GetProcessesByName(ProcessName))
        {
            using (proc)
            {
                if (!DesktopProcessProbe.IsSameSessionAndUser(proc))
                    continue;

                pids.Add(proc.Id);
            }
        }

        return pids.Count == 0 ? [] : EnumerateTopWindows(pids);
    }

    private static List<(nint Handle, int Pid)> EnumerateTopWindows(HashSet<int> pids)
    {
        var found = new List<(nint Handle, int Pid)>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (!pids.Contains(pid) || !IsWindowVisible(hwnd))
                return true;

            var cls = new StringBuilder(64);
            if (GetClassName(hwnd, cls, cls.Capacity) == 0 ||
                !string.Equals(cls.ToString(), ElectronWindowClass, StringComparison.Ordinal))
                return true;

            if (GetWindowTextLength(hwnd) == 0)
                return true;

            found.Add((hwnd, pid));
            return true;
        }, 0);
        return found;
    }

    private static InvokePattern? TryFindLink(nint hwnd, Guid id)
    {
        try
        {
            var document = AutomationElement.FromHandle(hwnd);
            return document is null ? null : FindLink(document, id);
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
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

    private static T? WaitUntil<T>(Func<T?> read, CancellationToken cancellationToken, TimeSpan maxWait) where T : class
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
        while (!cancellationToken.WaitHandle.WaitOne(75) && timeout.Elapsed < maxWait);
        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out int processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(nint hwnd);
}
