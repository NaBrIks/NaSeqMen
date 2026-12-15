// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using NaSeqMen.Nodes.Conversations;

namespace NaSeqMen.Nodes.Codex;

internal static class CodexDesktopWindow
{
    private const string PackageFamily = "OpenAI.Codex_2p2nqsd0c76g0";
    private static readonly string[] CandidateImages = ["ChatGPT", "Codex", "codex"];

    internal static DesktopAppPresence ProbePresence()
    {
        var sessionProcs = new List<Process>();
        try
        {
            Process? main = null;
            nint mainHwnd = 0;

            foreach (var image in CandidateImages)
            {
                foreach (var candidate in Process.GetProcessesByName(image))
                {
                    if (!DesktopProcessProbe.IsSameSessionAndUser(candidate))
                    {
                        candidate.Dispose();
                        continue;
                    }

                    sessionProcs.Add(candidate);
                    if (main is null && candidate.MainWindowHandle != 0 && IsCodexUiProcess(candidate, image))
                    {
                        main = candidate;
                        mainHwnd = candidate.MainWindowHandle;
                    }
                }
            }

            if (main is null || mainHwnd == 0)
            {
                var discoveredOffline = DesktopProcessProbe.DiscoverCodexDataDir(sessionProcs);
                return new DesktopAppPresence(false, 0, 0, null, discoveredOffline);
            }

            var exePath = DesktopProcessProbe.TryGetExecutablePath(main);
            var discovered = DesktopProcessProbe.DiscoverCodexDataDir(sessionProcs);
            return new DesktopAppPresence(true, main.Id, mainHwnd, exePath, discovered);
        }
        finally
        {
            foreach (var proc in sessionProcs)
                proc.Dispose();
        }
    }

    internal static void Open(Guid thread)
    {
        var window = FindMainWindow();
        if (window.Handle != 0 && DesktopForeground.ProcessId() != window.ProcessId)
        {
            // Ask the existing window to show even if the URI selects the chat it already displays.
            const int show = 5; // SW_SHOW preserves the size of a visible maximized window.
            DesktopForeground.ShowWindowAsync(window.Handle, show);
            DesktopForeground.BringForward(window.Handle);
        }
        using var activation = Process.Start(new ProcessStartInfo(CodexDesktopSource.ThreadUri(thread))
        {
            UseShellExecute = true
        });
    }

    private static (nint Handle, int ProcessId) FindMainWindow()
    {
        (nint Handle, int ProcessId) result = default;
        foreach (var image in CandidateImages)
        {
            foreach (var candidate in Process.GetProcessesByName(image))
            {
                using (candidate)
                {
                    if (result.Handle != 0) continue;
                    if (!DesktopProcessProbe.IsSameSessionAndUser(candidate)) continue;
                    var window = candidate.MainWindowHandle;
                    if (window != 0 && IsCodexUiProcess(candidate, image))
                        result = (window, candidate.Id);
                }
            }
        }
        return result;
    }

    private static bool IsCodexUiProcess(Process process, string imageName)
        => IsCodexPackage(process.Id) ||
           string.Equals(imageName, "Codex", StringComparison.OrdinalIgnoreCase);

    private static bool IsCodexPackage(int processId)
    {
        const uint queryLimitedInformation = 0x1000;
        const int maxPackageFamilyLength = 65;
        using var process = OpenProcess(queryLimitedInformation, false, processId);
        if (process.IsInvalid) return false;
        var family = new StringBuilder(maxPackageFamilyLength);
        uint length = maxPackageFamilyLength;
        return GetPackageFamilyName(process, ref length, family) == 0 &&
            family.ToString().Equals(PackageFamily, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFamilyName(SafeProcessHandle process, ref uint length, StringBuilder family);
}
