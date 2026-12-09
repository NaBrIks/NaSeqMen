// SPDX-License-Identifier: MIT
using System.IO;
using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace NaSeqMen.Nodes.Codex;

internal sealed class ReadOnlySqlite : IDisposable
{
    private const int Ok = 0;
    private const int Row = 100;
    private const int Done = 101;
    private const int OpenReadOnly = 0x00000001;
    private const int OpenUri = 0x00000040;
    private readonly nint _database;

    internal ReadOnlySqlite(string path)
    {
        var code = Native.Open(ReadOnlyUri(path), out _database, OpenReadOnly | OpenUri, 0);
        try
        {
            Check(code);
            Check(Native.BusyTimeout(_database, 750));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void AttachHistory(string path)
    {
        using var statement = Prepare("ATTACH DATABASE ?1 AS history");
        statement.BindText(1, ReadOnlyUri(path));
        statement.MoveNext();
    }

    internal Statement Prepare(string sql)
    {
        Check(Native.Prepare(_database, sql, -1, out var handle, 0));
        return new Statement(this, handle);
    }

    private static string ReadOnlyUri(string path) => new Uri(path).AbsoluteUri + "?mode=ro";

    private void Check(int code)
    {
        if (code != Ok)
        {
            var detail = _database == 0 ? null : Marshal.PtrToStringUTF8(Native.ErrorMessage(_database));
            throw new IOException($"SQLite {code}: {detail}");
        }
    }

    public void Dispose()
    {
        if (_database != 0)
            Native.Close(_database);
    }

    internal sealed class Statement(ReadOnlySqlite database, nint handle) : IDisposable
    {
        internal void BindText(int index, string text) =>
            database.Check(Native.BindText(handle, index, text, -1, new nint(-1)));

        internal bool MoveNext()
        {
            var code = Native.Step(handle);
            if (code == Row)
                return true;
            if (code != Done)
                database.Check(code);
            return false;
        }

        internal string Text(int column) => Marshal.PtrToStringUTF8(Native.ColumnText(handle, column)) ?? "";

        public void Dispose() => Native.Finalize(handle);
    }

    private static class Native
    {
        private const string Dll = "winsqlite3.dll";

        [DllImport(Dll, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint database, int flags, nint vfs);

        [DllImport(Dll, EntryPoint = "sqlite3_close", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Close(nint database);

        [DllImport(Dll, EntryPoint = "sqlite3_errmsg", CallingConvention = CallingConvention.Cdecl)]
        internal static extern nint ErrorMessage(nint database);

        [DllImport(Dll, EntryPoint = "sqlite3_busy_timeout", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int BusyTimeout(nint database, int milliseconds);

        [DllImport(Dll, EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Prepare(nint database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length,
            out nint statement, nint remaining);

        [DllImport(Dll, EntryPoint = "sqlite3_bind_text", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int BindText(nint statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value,
            int length, nint dispose);

        [DllImport(Dll, EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Step(nint statement);

        [DllImport(Dll, EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
        internal static extern nint ColumnText(nint statement, int column);

        [DllImport(Dll, EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Finalize(nint statement);
    }
}
