// SPDX-License-Identifier: MIT
using System.Runtime.InteropServices;

namespace NaSeqMen.Nodes.Conversations;

internal static class DesktopForeground
{
    internal static int ProcessId()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        return id;
    }

    internal static void BringForward(nint window)
    {
        if (IsIconic(window)) ShowWindowAsync(window, 9); // SW_RESTORE
        if (SetForegroundWindow(window)) return;

        var foreground = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var current = GetCurrentThreadId();
        // The graph can invoke this from a worker without a Windows input queue.
        if (foreground == 0 || foreground == current || !IsGUIThread(true) || !AttachThreadInput(current, foreground, true)) return;
        try
        {
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally
        {
            AttachThreadInput(current, foreground, false);
        }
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
    private static extern bool AttachThreadInput(uint current, uint target, bool attach);
}
