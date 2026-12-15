// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NaSeqMen.Nodes.Conversations;

internal sealed record DesktopAppPresence(
    bool IsOnline,
    int ProcessId,
    nint WindowHandle,
    string? ExecutablePath,
    string? DiscoveredDataDir);

internal static class DesktopProcessProbe
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessVmRead = 0x0010;
    private const uint TokenQuery = 0x0008;
    private const int TokenUserInfoClass = 1;
    private const int ProcessBasicInformationClass = 0;

    private static readonly int CurrentSessionId = Process.GetCurrentProcess().SessionId;
    private static readonly string? CurrentUserSid = ReadCurrentUserSid();

    private static string? ReadCurrentUserSid()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            return WindowsIdentity.GetCurrent().User?.Value;
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsSameSessionAndUser(Process candidate)
    {
        if (!OperatingSystem.IsWindows())
            return true;

        try
        {
            if (candidate.SessionId != CurrentSessionId)
                return false;

            using var process = OpenProcess(ProcessQueryLimitedInformation, false, candidate.Id);
            if (process.IsInvalid)
                return false;

            if (!OpenProcessToken(process, TokenQuery, out var token))
                return false;

            using (token)
            {
                if (string.IsNullOrEmpty(CurrentUserSid))
                    return true;

                var procSid = ReadTokenUserSid(token);
                return procSid is not null &&
                       string.Equals(procSid, CurrentUserSid, StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
            return false;
        }
    }

    internal static string? TryGetExecutablePath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    internal static string ResolveDataDirectory(
        string? configuredOverride,
        string? discoveredFromProcess,
        ref string? cachedLastPath,
        string envVarName,
        params string[] profileRelativeSegments)
    {
        var explicitDir = configuredOverride?.Trim();
        if (!string.IsNullOrEmpty(explicitDir))
        {
            if (!Path.IsPathFullyQualified(explicitDir))
                throw new IOException($"{envVarName} dataDirectory must be an absolute path.");
            return explicitDir;
        }

        if (!string.IsNullOrWhiteSpace(discoveredFromProcess) && Path.IsPathFullyQualified(discoveredFromProcess))
        {
            cachedLastPath = discoveredFromProcess;
            return discoveredFromProcess;
        }

        if (!string.IsNullOrWhiteSpace(cachedLastPath))
            return cachedLastPath;

        var envPath = Environment.GetEnvironmentVariable(envVarName)?.Trim();
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            if (!Path.IsPathFullyQualified(envPath))
                throw new IOException($"{envVarName} must be an absolute path.");
            return envPath;
        }

        var parts = new string[profileRelativeSegments.Length + 1];
        parts[0] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Array.Copy(profileRelativeSegments, 0, parts, 1, profileRelativeSegments.Length);
        return Path.Combine(parts);
    }

    internal static string? DiscoverCodexDataDir(IReadOnlyList<Process> sessionProcesses)
    {
        foreach (var proc in sessionProcesses)
        {
            if (!TryReadProcessParameters(proc.Id, out var cmdLine, out var env))
                continue;

            if (env is not null && env.TryGetValue("CODEX_HOME", out var codexHome) && IsExistingAbsoluteDir(codexHome))
                return codexHome;

            var cliHome = ExtractFlagValue(cmdLine, "--codex-home");
            if (IsExistingAbsoluteDir(cliHome))
                return cliHome;
        }

        foreach (var proc in sessionProcesses)
        {
            var exe = TryGetExecutablePath(proc);
            if (!string.IsNullOrEmpty(exe) &&
                !exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            {
                var exeDir = Path.GetDirectoryName(exe);
                if (!string.IsNullOrEmpty(exeDir))
                {
                    foreach (var rel in new[] { ".codex", "data" })
                    {
                        var candidate = Path.Combine(exeDir, rel);
                        if (ContainsMatchingFile(candidate, "state_*.sqlite", "state.sqlite"))
                            return candidate;
                    }
                }
            }

            if (TryReadProcessParameters(proc.Id, out _, out var env) &&
                env is not null &&
                env.TryGetValue("USERPROFILE", out var procProfile) &&
                IsExistingAbsoluteDir(procProfile))
            {
                var candidate = Path.Combine(procProfile, ".codex");
                if (Directory.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    internal static string? DiscoverAntigravityDataDir(IReadOnlyList<Process> sessionProcesses)
    {
        foreach (var proc in sessionProcesses)
        {
            if (!TryReadProcessParameters(proc.Id, out var cmdLine, out var env))
                continue;

            if (env is not null)
            {
                if (env.TryGetValue("ANTIGRAVITY_APP_DATA_DIR", out var agDir) && IsExistingAbsoluteDir(agDir))
                    return agDir;

                if (env.TryGetValue("GEMINI_HOME", out var geminiHome) && IsExistingAbsoluteDir(geminiHome))
                {
                    var agCandidate = Path.Combine(geminiHome, "antigravity");
                    if (Directory.Exists(agCandidate))
                        return agCandidate;
                }
            }

            var cliAppData = ExtractFlagValue(cmdLine, "--app-data-dir");
            if (IsExistingAbsoluteDir(cliAppData))
                return cliAppData;

            var importDataDir = ExtractImportDataDir(cmdLine);
            if (IsExistingAbsoluteDir(importDataDir))
                return importDataDir;
        }

        foreach (var proc in sessionProcesses)
        {
            var exe = TryGetExecutablePath(proc);
            if (!string.IsNullOrEmpty(exe))
            {
                var exeDir = Path.GetDirectoryName(exe);
                if (!string.IsNullOrEmpty(exeDir))
                {
                    foreach (var candidate in new[]
                    {
                        Path.Combine(exeDir, "data", ".gemini", "antigravity"),
                        Path.Combine(exeDir, ".gemini", "antigravity"),
                        Path.Combine(exeDir, "data"),
                    })
                    {
                        if (ContainsMatchingFile(candidate, "conversation_summaries*.db"))
                            return candidate;
                    }
                }
            }

            if (TryReadProcessParameters(proc.Id, out var cmdLine, out var env))
            {
                var userDataDir = ExtractFlagValue(cmdLine, "--user-data-dir");
                if (!string.IsNullOrWhiteSpace(userDataDir) && Path.IsPathFullyQualified(userDataDir))
                {
                    var parent = Path.GetDirectoryName(userDataDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    foreach (var candidate in new[]
                    {
                        Path.Combine(userDataDir, ".gemini", "antigravity"),
                        parent is not null ? Path.Combine(parent, ".gemini", "antigravity") : string.Empty,
                    })
                    {
                        if (!string.IsNullOrEmpty(candidate) && ContainsMatchingFile(candidate, "conversation_summaries*.db"))
                            return candidate;
                    }
                }

                if (env is not null && env.TryGetValue("USERPROFILE", out var procProfile) && IsExistingAbsoluteDir(procProfile))
                {
                    var candidate = Path.Combine(procProfile, ".gemini", "antigravity");
                    if (Directory.Exists(candidate))
                        return candidate;
                }
            }
        }

        return null;
    }

    internal static bool TryReadProcessParameters(
        int pid,
        out string? commandLine,
        out Dictionary<string, string>? environment)
    {
        commandLine = null;
        environment = null;

        if (!OperatingSystem.IsWindows() || nint.Size != 8)
            return false;

        try
        {
            using var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessVmRead, false, pid);
            if (handle.IsInvalid)
                return false;

            var pbiSize = Marshal.SizeOf<ProcessBasicInformation>();
            var status = NtQueryInformationProcess(handle, ProcessBasicInformationClass, out var pbi, pbiSize, out _);
            if (status != 0 || pbi.PebBaseAddress == 0)
                return false;

            if (!TryReadIntPtr(handle, pbi.PebBaseAddress + 0x20, out var procParams) || procParams == 0)
                return false;

            // RTL_USER_PROCESS_PARAMETERS (x64): CommandLine UNICODE_STRING at +0x70
            if (TryReadUnicodeString(handle, procParams + 0x70, out var cmd))
                commandLine = cmd;

            // Environment pointer at +0x80, EnvironmentSize (nuint) at +0x3F0
            if (TryReadIntPtr(handle, procParams + 0x80, out var envPtr) && envPtr != 0)
            {
                nuint envSize = 0;
                if (TryReadBytes(handle, procParams + 0x3F0, 8, out var sizeBuf))
                    envSize = (nuint)BitConverter.ToUInt64(sizeBuf, 0);

                environment = ReadEnvironmentBlock(handle, envPtr, envSize);
            }

            return commandLine is not null || environment is not null;
        }
        catch
        {
            return false;
        }
    }

    private static string? ExtractFlagValue(string? commandLine, string flag)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return null;

        var idx = commandLine.IndexOf(flag, StringComparison.OrdinalIgnoreCase);
        while (idx >= 0)
        {
            var after = idx + flag.Length;
            if (idx == 0 || char.IsWhiteSpace(commandLine[idx - 1]))
            {
                if (after < commandLine.Length && (commandLine[after] == '=' || char.IsWhiteSpace(commandLine[after])))
                {
                    var pos = after + 1;
                    while (pos < commandLine.Length && char.IsWhiteSpace(commandLine[pos]))
                        pos++;
                    if (pos >= commandLine.Length)
                        return null;

                    if (commandLine[pos] == '"')
                    {
                        var end = commandLine.IndexOf('"', pos + 1);
                        return end > pos ? commandLine[(pos + 1)..end] : commandLine[(pos + 1)..];
                    }

                    var endWs = pos;
                    while (endWs < commandLine.Length && !char.IsWhiteSpace(commandLine[endWs]))
                        endWs++;
                    return commandLine[pos..endWs];
                }
            }

            idx = commandLine.IndexOf(flag, after, StringComparison.OrdinalIgnoreCase);
        }

        return null;
    }

    private static string? ExtractImportDataDir(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return null;

        var idx = commandLine.IndexOf("--import=", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return null;

        var valStart = idx + "--import=".Length;
        if (valStart < commandLine.Length && commandLine[valStart] == '"')
            valStart++;

        const string marker = "/lib/node_modules/";
        var markerIdx = commandLine.IndexOf(marker, valStart, StringComparison.OrdinalIgnoreCase);
        if (markerIdx <= valStart)
            return null;

        var rawUri = commandLine[valStart..markerIdx];
        if (Uri.TryCreate(rawUri, UriKind.Absolute, out var uri) && uri.IsFile)
            return uri.LocalPath;

        return null;
    }

    private static bool IsExistingAbsoluteDir(string? path)
        => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && Directory.Exists(path);

    private static bool ContainsMatchingFile(string directory, params string[] patterns)
    {
        if (!Directory.Exists(directory))
            return false;

        foreach (var pattern in patterns)
        {
            try
            {
                if (Directory.EnumerateFiles(directory, pattern).Any())
                    return true;
            }
            catch
            {
                // Ignore transient directory access issues.
            }
        }
        return false;
    }

    private static Dictionary<string, string>? ReadEnvironmentBlock(SafeProcessHandle handle, nint envPtr, nuint declaredSize)
    {
        const int maxBytes = 256 * 1024;
        var bytesToRead = declaredSize > 0 && declaredSize <= (nuint)maxBytes
            ? (int)declaredSize
            : maxBytes;

        if (!TryReadEnvironmentBytes(handle, envPtr, bytesToRead, out var buffer))
            return null;

        var chars = Encoding.Unicode.GetString(buffer);
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pos = 0;
        while (pos < chars.Length)
        {
            var nul = chars.IndexOf('\0', pos);
            if (nul < 0 || nul == pos)
                break;

            var entry = chars[pos..nul];
            var eq = entry.IndexOf('=');
            if (eq > 0)
                dict[entry[..eq]] = entry[(eq + 1)..];
            pos = nul + 1;
        }
        return dict;
    }

    private static bool TryReadEnvironmentBytes(SafeProcessHandle handle, nint address, int maxBytes, out byte[] data)
    {
        // Try full declared read first; if size was unknown/unreadable at tail, read page chunks up to double-null.
        if (TryReadBytes(handle, address, maxBytes, out data))
            return true;

        using var ms = new MemoryStream();
        const int chunkSize = 4096;
        var offset = 0;
        while (offset < maxBytes)
        {
            if (!TryReadBytes(handle, address + offset, Math.Min(chunkSize, maxBytes - offset), out var chunk))
                break;

            ms.Write(chunk, 0, chunk.Length);
            offset += chunk.Length;

            // Check for UTF-16 double-null terminator (four zero bytes aligned on 2-byte boundary).
            var raw = ms.GetBuffer();
            var len = (int)ms.Length;
            for (var i = Math.Max(0, len - chunk.Length - 2); i + 3 < len; i += 2)
            {
                if (raw[i] == 0 && raw[i + 1] == 0 && raw[i + 2] == 0 && raw[i + 3] == 0)
                {
                    data = ms.ToArray();
                    return true;
                }
            }
        }

        data = ms.ToArray();
        return data.Length > 0;
    }

    private static string? ReadTokenUserSid(SafeAccessTokenHandle token)
    {
        GetTokenInformation(token, TokenUserInfoClass, nint.Zero, 0, out var needed);
        if (needed == 0)
            return null;

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!GetTokenInformation(token, TokenUserInfoClass, buffer, needed, out _))
                return null;

            var sidPtr = Marshal.ReadIntPtr(buffer);
            if (sidPtr == 0 || !ConvertSidToStringSidW(sidPtr, out var strPtr))
                return null;

            try
            {
                return Marshal.PtrToStringUni(strPtr);
            }
            finally
            {
                LocalFree(strPtr);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool TryReadUnicodeString(SafeProcessHandle handle, nint address, out string? value)
    {
        value = null;
        if (!TryReadBytes(handle, address, 16, out var header))
            return false;

        var byteLen = BitConverter.ToUInt16(header, 0);
        var bufPtr = (nint)BitConverter.ToInt64(header, 8);
        if (byteLen == 0 || byteLen > 32768 || bufPtr == 0)
            return false;

        if (!TryReadBytes(handle, bufPtr, byteLen, out var strBytes))
            return false;

        value = Encoding.Unicode.GetString(strBytes);
        return true;
    }

    private static bool TryReadIntPtr(SafeProcessHandle handle, nint address, out nint value)
    {
        value = 0;
        if (!TryReadBytes(handle, address, 8, out var buf))
            return false;
        value = (nint)BitConverter.ToInt64(buf, 0);
        return true;
    }

    private static bool TryReadBytes(SafeProcessHandle handle, nint address, int count, out byte[] buffer)
    {
        buffer = new byte[count];
        if (!ReadProcessMemory(handle, address, buffer, count, out var bytesRead) || bytesRead == 0)
            return false;
        if (bytesRead < count)
            Array.Resize(ref buffer, (int)bytesRead);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public nint Reserved1;
        public nint PebBaseAddress;
        public nint Reserved2_0;
        public nint Reserved2_1;
        public nint UniqueProcessId;
        public nint Reserved3;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(
        SafeProcessHandle process,
        nint baseAddress,
        [Out] byte[] buffer,
        nint size,
        out nint numberOfBytesRead);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        SafeProcessHandle processHandle,
        int processInformationClass,
        out ProcessBasicInformation processInformation,
        int processInformationLength,
        out int returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(
        SafeProcessHandle processHandle,
        uint desiredAccess,
        out SafeAccessTokenHandle tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        SafeAccessTokenHandle tokenHandle,
        int tokenInformationClass,
        nint tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertSidToStringSidW(nint sid, out nint stringSid);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);
}
