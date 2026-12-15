// SPDX-License-Identifier: MIT
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NaSeqMen.Nodes.Antigravity;

internal sealed class AntigravityReceipts(string path)
{
    private sealed record Journal(int Version, Dictionary<string, DateTimeOffset> Opened);

    private readonly string _mutexName = "Local\\NaSeqMen.Antigravity." + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));

    internal static AntigravityReceipts ForWorkspace()
    {
        var configured = Environment.GetEnvironmentVariable("NASEQMEN_ANTIGRAVITY_RECEIPTS");
        if (!string.IsNullOrWhiteSpace(configured) && !Path.IsPathFullyQualified(configured))
            throw new InvalidDataException("NASEQMEN_ANTIGRAVITY_RECEIPTS must be an absolute path.");

        var workspace = Environment.GetEnvironmentVariable("NASEQMEN_WORKSPACE");
        var directory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var defaultPath = string.IsNullOrWhiteSpace(workspace)
            ? Path.Combine(directory, "NaSeqMen", "Antigravity", (Environment.GetEnvironmentVariable("NASEQMEN_PORT") ?? "17980") + ".json")
            : Path.GetFullPath(workspace) + ".antigravity-read.json";

        return new AntigravityReceipts(string.IsNullOrWhiteSpace(configured) ? defaultPath : configured);
    }

    internal Dictionary<string, DateTimeOffset> LoadAll()
    {
        using var mutex = new Mutex(false, _mutexName);
        AcquireMutex(mutex);
        try
        {
            return new Dictionary<string, DateTimeOffset>(LoadUnlocked().Opened, StringComparer.Ordinal);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    internal void RecordOpen(string id, DateTimeOffset openedAt)
    {
        using var mutex = new Mutex(false, _mutexName);
        AcquireMutex(mutex);
        try
        {
            var journal = LoadUnlocked();
            journal.Opened[id] = openedAt;
            SaveUnlocked(journal);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static void AcquireMutex(Mutex mutex)
    {
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                throw new IOException("antigravity.receipts_busy");
        }
        catch (AbandonedMutexException)
        {
            // Previous writer exited; last atomic rename is authoritative.
        }
    }

    private Journal LoadUnlocked()
    {
        try
        {
            using var file = File.OpenRead(path);
            var journal = JsonSerializer.Deserialize<Journal>(file);
            return journal is { Version: 1, Opened: not null }
                ? journal
                : new Journal(1, new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return new Journal(1, new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal));
        }
    }

    private void SaveUnlocked(Journal journal)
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
