// SPDX-License-Identifier: MIT
using System.Runtime.InteropServices;

namespace NaSeqMen.Nodes.Conversations;

internal static class DesktopForeground
{
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpShowWindow = 0x0040;
    private static readonly nint HwndTopMost = -1;
    private static readonly nint HwndNoTopMost = -2;

    internal static int ProcessId()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        return id;
    }

    internal static void BringForward(nint window)
    {
        if (window == 0)
            return;

        ShowWindowAsync(window, IsIconic(window) ? SwRestore : SwShow);
        if (SetForegroundWindow(window))
            return;

        var foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var targetThread = GetWindowThreadProcessId(window, out var targetPid);
        var currentThread = GetCurrentThreadId();

        // The graph invokes window activation from worker threads locked out by Windows Foreground Lock.
        var attachedFg = false;
        var attachedTarget = false;
        try
        {
            if (IsGUIThread(true))
            {
                if (foregroundThread != 0 && foregroundThread != currentThread)
                    attachedFg = AttachThreadInput(currentThread, foregroundThread, true);
                if (targetThread != 0 && targetThread != currentThread && targetThread != foregroundThread)
                    attachedTarget = AttachThreadInput(currentThread, targetThread, true);
            }

            SetWindowPos(window, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
            SetWindowPos(window, HwndNoTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally
        {
            if (attachedTarget)
                AttachThreadInput(currentThread, targetThread, false);
            if (attachedFg)
                AttachThreadInput(currentThread, foregroundThread, false);
        }

        if (ProcessId() != targetPid)
            SwitchToThisWindow(window, true);
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool IsGUIThread(bool convert);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out int processId);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")]
    internal static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(nint window);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint current, uint target, bool attach);
    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(nint hWnd, bool fAltTab);
}
