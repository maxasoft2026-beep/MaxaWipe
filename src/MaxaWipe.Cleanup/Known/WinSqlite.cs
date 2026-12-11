using System.Runtime.InteropServices;
using System.Text;

namespace MaxaWipe.Cleanup.Known;

/// <summary>
/// Минимален достъп до SQLite през вградения в Windows 10/11 winsqlite3.dll (без външни пакети).
/// Ползва се за историята на Firefox (places.sqlite) – там са и отметките, затова файлът не се трие, а
/// се махат само редовете с историята.
/// </summary>
public sealed class WinSqlite : IDisposable
{
    private IntPtr _db;

    public WinSqlite(string path)
    {
        int rc = sqlite3_open_v2(Utf8(path), out _db, 0x2 /* READWRITE */, IntPtr.Zero);
        if (rc != 0) { var msg = Error(); Dispose(); throw new IOException($"SQLite ({rc}): {msg}"); }
        sqlite3_busy_timeout(_db, 3000);
    }

    /// <summary>Изпълнява SQL (без резултат).</summary>
    public void Exec(string sql)
    {
        int rc = sqlite3_exec(_db, Utf8(sql), IntPtr.Zero, IntPtr.Zero, out var err);
        if (rc != 0)
        {
            var msg = err != IntPtr.Zero ? Marshal.PtrToStringUTF8(err) : Error();
            if (err != IntPtr.Zero) sqlite3_free(err);
            throw new IOException($"SQLite ({rc}): {msg}");
        }
    }

    /// <summary>Едно число (напр. COUNT(*)).</summary>
    public long Scalar(string sql)
    {
        if (sqlite3_prepare_v2(_db, Utf8(sql), -1, out var st, IntPtr.Zero) != 0) throw new IOException("SQLite: " + Error());
        try { return sqlite3_step(st) == 100 /* ROW */ ? sqlite3_column_int64(st, 0) : 0; }
        finally { sqlite3_finalize(st); }
    }

    /// <summary>Има ли колона в таблица (схемата на Firefox се мени с версиите).</summary>
    public bool HasColumn(string table, string column) =>
        Scalar($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{column}'") > 0;

    public bool HasTable(string table) =>
        Scalar($"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{table}'") > 0;

    private string Error() => _db == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(sqlite3_errmsg(_db)) ?? "";

    public void Dispose()
    {
        if (_db != IntPtr.Zero) { sqlite3_close_v2(_db); _db = IntPtr.Zero; }
    }

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + "\0");

    private const string Dll = "winsqlite3.dll";
    [DllImport(Dll)] private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Dll)] private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Dll)] private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err);
    [DllImport(Dll)] private static extern void sqlite3_free(IntPtr p);
    [DllImport(Dll)] private static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(Dll)] private static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(Dll)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr stmt, IntPtr tail);
    [DllImport(Dll)] private static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Dll)] private static extern long sqlite3_column_int64(IntPtr stmt, int col);
    [DllImport(Dll)] private static extern int sqlite3_finalize(IntPtr stmt);

    /// <summary>Създава нова празна база (само за тестовете).</summary>
    public static WinSqlite Create(string path)
    {
        int rc = sqlite3_open_v2(Utf8(path), out var db, 0x2 | 0x4 /* READWRITE | CREATE */, IntPtr.Zero);
        if (rc != 0) throw new IOException($"SQLite ({rc})");
        sqlite3_close_v2(db);
        return new WinSqlite(path);
    }
}
