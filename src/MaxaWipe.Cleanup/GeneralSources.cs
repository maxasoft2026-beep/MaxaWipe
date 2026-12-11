using System.Runtime.InteropServices;
using System.Security.Principal;

namespace MaxaWipe.Cleanup;

// MaxaWipe (стъпка 2): източници за общото почистване на Windows. Работят САМО в режим „всичко“ –
// не са свързани с определен диск или папка. В MaxaVault ги няма.

/// <summary>Временните файлове: %TEMP% на потребителя и C:\Windows\Temp (иска админ права).</summary>
public sealed class TempFilesSource(IEnumerable<(string Folder, string Category)>? folders = null,
    TimeSpan? minAge = null, Func<DateTime>? now = null) : ITraceSource
{
    public const string CategoryUser = "Временни файлове – потребител";
    public const string CategoryWindows = "Временни файлове – Windows";

    /// <summary>По-новите са без отметка – може да ги ползва отворена програма.</summary>
    public static readonly TimeSpan DefaultMinAge = TimeSpan.FromHours(24);

    private readonly (string Folder, string Category)[] _folders = (folders ??
    [
        (Path.GetTempPath(), CategoryUser),
        (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), CategoryWindows),
    ]).ToArray();

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var items = new List<TraceItem>();
        if (ctx.Mode != TraceMode.All) return items;
        var limit = (now ?? (() => DateTime.Now))() - (minAge ?? DefaultMinAge);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, category) in _folders)
        {
            var full = Path.GetFullPath(folder).TrimEnd('\\');
            if (!seen.Add(full) || !Directory.Exists(full)) continue;
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(full).ToList(); }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var e in entries)
            {
                var (size, newest) = FileTools.Measure(e);
                string path = e;
                items.Add(new TraceItem(category, full, Path.GetFileName(e), () => FileTools.Delete(path, ctx.Secure))
                {
                    Size = size,
                    Recommended = newest < limit,
                });
            }
        }
        return items;
    }
}

/// <summary>Кешът на миниатюрите и иконите (thumbcache_*.db, iconcache_*.db). Заетите – при рестарт.</summary>
public sealed class ThumbnailCacheSource(string? folder = null) : ITraceSource
{
    public const string Category = "Кеш на миниатюрите и иконите";
    private readonly string _folder = folder ?? ThumbnailCacheCleaner.DefaultFolder;

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var items = new List<TraceItem>();
        if (ctx.Mode != TraceMode.All || !Directory.Exists(_folder)) return items;
        foreach (var f in Directory.EnumerateFiles(_folder, "*.db"))
        {
            var n = Path.GetFileName(f);
            if (!n.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase) &&
                !n.StartsWith("iconcache_", StringComparison.OrdinalIgnoreCase)) continue;
            string file = f;
            items.Add(new TraceItem(Category, _folder, n, () => FileTools.DeleteOrSchedule(file)) { Size = FileTools.Measure(f).Size });
        }
        return items;
    }
}

/// <summary>
/// Отчетите за сривове: WER (на потребителя и общите), CrashDumps, C:\Windows\Minidump и MEMORY.DMP.
/// Общите и тези в C:\Windows искат админ права.
/// </summary>
public sealed class CrashReportsSource(IEnumerable<string>? folders = null, IEnumerable<string>? files = null) : ITraceSource
{
    public const string Category = "Отчети за сривове";

    public static IEnumerable<string> DefaultFolders()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var root in new[] { Path.Combine(local, @"Microsoft\Windows\WER"), Path.Combine(common, @"Microsoft\Windows\WER") })
            foreach (var sub in new[] { "ReportArchive", "ReportQueue", "Temp" })
                yield return Path.Combine(root, sub);
        yield return Path.Combine(local, "CrashDumps");
        yield return Path.Combine(win, "Minidump");
        yield return Path.Combine(win, "LiveKernelReports");
    }

    public static IEnumerable<string> DefaultFiles() =>
        [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "MEMORY.DMP")];

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var items = new List<TraceItem>();
        if (ctx.Mode != TraceMode.All) return items;
        foreach (var folder in folders ?? DefaultFolders())
        {
            if (!Directory.Exists(folder)) continue;
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(folder).ToList(); }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var e in entries)
            {
                string path = e;
                items.Add(new TraceItem(Category, folder, Path.GetFileName(e), () => FileTools.Delete(path, ctx.Secure))
                    { Size = FileTools.Measure(e).Size });
            }
        }
        foreach (var f in files ?? DefaultFiles())
        {
            if (!File.Exists(f)) continue;
            string file = f;
            items.Add(new TraceItem(Category, Path.GetDirectoryName(f)!, Path.GetFileName(f), () => FileTools.Delete(file, ctx.Secure))
                { Size = FileTools.Measure(f).Size });
        }
        return items;
    }
}

/// <summary>Кошчето – по един елемент за всеки диск. При сигурно изтриване първо се презаписва съдържанието.</summary>
public sealed class RecycleBinSource : ITraceSource
{
    public const string Category = "Кошче";

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var items = new List<TraceItem>();
        if (ctx.Mode != TraceMode.All) return items;
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady))
        {
            var root = d.RootDirectory.FullName;
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(root, ref info) != 0 || info.i64NumItems == 0) continue;
            string r = root;
            items.Add(new TraceItem(Category, root, $"{info.i64NumItems}", () =>
            {
                if (ctx.Secure && sid != null)
                {
                    var bin = Path.Combine(r, "$Recycle.Bin", sid);
                    if (Directory.Exists(bin)) RecycleBin.Wipe([bin]);
                }
                SHEmptyRecycleBin(IntPtr.Zero, r, 0x1 | 0x2 | 0x4); // без въпроси, ход и звук
            }) { Size = info.i64Size });
        }
        return items;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
}

/// <summary>Файлове и папки: размер и изтриване, БЕЗ да се влиза във връзки (junction/symlink) към други места.</summary>
public static class FileTools
{
    /// <summary>Размер и най-новата дата на промяна (за папка – на всичко вътре). Връзките не се следват.</summary>
    public static (long Size, DateTime Newest) Measure(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (fi.Exists) return (fi.Length, fi.LastWriteTime);
            var di = new DirectoryInfo(path);
            if (!di.Exists) return (0, DateTime.MinValue);
            if (di.Attributes.HasFlag(FileAttributes.ReparsePoint)) return (0, di.LastWriteTime);
            long size = 0;
            var newest = di.LastWriteTime;
            var stack = new Stack<DirectoryInfo>([di]);
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                IEnumerable<FileSystemInfo> children;
                try { children = cur.EnumerateFileSystemInfos().ToList(); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { continue; }
                foreach (var c in children)
                {
                    if (c.LastWriteTime > newest) newest = c.LastWriteTime;
                    if (c is FileInfo f) size += f.Length;
                    else if (c is DirectoryInfo sd && !sd.Attributes.HasFlag(FileAttributes.ReparsePoint)) stack.Push(sd);
                }
            }
            return (size, newest);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return (0, DateTime.MinValue); }
    }

    /// <summary>
    /// Трие файл или папка (по избор с презаписване). В папките трие каквото може; връзките към други
    /// места маха само като връзки (без съдържанието им). Ако нещо е заето – IOException с броя.
    /// </summary>
    public static void Delete(string path, bool secure)
    {
        if (File.Exists(path))
        {
            ClearReadOnly(path);
            SecureDelete.File(path, secure);
            return;
        }
        var di = new DirectoryInfo(path);
        if (!di.Exists) return;
        int failed = 0;
        DeleteDir(di, secure, ref failed);
        if (failed > 0) throw new IOException($"заети или без достъп: {failed}");
    }

    /// <summary>Трие СЪДЪРЖАНИЕТО на папката (самата папка остава – някои програми очакват да я има).</summary>
    public static void DeleteContents(string path, bool secure)
    {
        var di = new DirectoryInfo(path);
        if (!di.Exists || di.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        int failed = 0;
        foreach (var c in di.EnumerateFileSystemInfos().ToList())
        {
            if (c is DirectoryInfo sd) DeleteDir(sd, secure, ref failed);
            else
            {
                try { ClearReadOnly(c.FullName); SecureDelete.File(c.FullName, secure); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
            }
        }
        if (failed > 0) throw new IOException($"заети или без достъп: {failed}");
    }

    private static void DeleteDir(DirectoryInfo di, bool secure, ref int failed)
    {
        if (di.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            try { di.Delete(false); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
            return;
        }
        List<FileSystemInfo> children;
        try { children = di.EnumerateFileSystemInfos().ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; return; }
        foreach (var c in children)
        {
            if (c is DirectoryInfo sd) DeleteDir(sd, secure, ref failed);
            else
            {
                try { ClearReadOnly(c.FullName); SecureDelete.File(c.FullName, secure); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
            }
        }
        try { di.Delete(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
    }

    private static void ClearReadOnly(string file)
    {
        var a = File.GetAttributes(file);
        if (a.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, a & ~FileAttributes.ReadOnly);
    }

    /// <summary>Трие; ако е заето – маркира за изтриване при рестарт (иска админ права) и хвърля PendingRebootException.</summary>
    public static void DeleteOrSchedule(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (MoveFileEx(file, null, 0x4 /* MOVEFILE_DELAY_UNTIL_REBOOT */)) throw new PendingRebootException(file);
            throw;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string? newName, int flags);
}
