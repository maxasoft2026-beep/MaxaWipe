using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;

namespace MaxaWipe.Cleanup;

/// <summary>
/// Временните и резервните копия на Excel и Word за файловете от контейнера
/// (AutoRecover на Excel, .asd на Word, „незаписани файлове“ на Office) – по имената на файловете.
/// Пипат се само записи, чието име съдържа името на файл от контейнера.
/// </summary>
public static class OfficeTempCleaner
{
    public static IEnumerable<string> DefaultFolders()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return
        [
            Path.Combine(roaming, @"Microsoft\Excel"),
            Path.Combine(roaming, @"Microsoft\Word"),
            Path.Combine(local, @"Microsoft\Office\UnsavedFiles"),
        ];
    }

    /// <summary>Какво би изтрило (на сухо).</summary>
    public static List<string> Find(IEnumerable<string> docNames, IEnumerable<string>? folders = null)
    {
        var bases = docNames.Select(Path.GetFileNameWithoutExtension).Where(b => b is { Length: >= 3 })
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var res = new List<string>();
        if (bases.Count == 0) return res;
        foreach (var folder in (folders ?? DefaultFolders()).Where(Directory.Exists))
            foreach (var e in Directory.EnumerateFileSystemEntries(folder))
            {
                var name = Path.GetFileName(e);
                if (name.Equals("XLSTART", StringComparison.OrdinalIgnoreCase) || name.Equals("STARTUP", StringComparison.OrdinalIgnoreCase)) continue;
                if (bases.Any(b => name.Contains(b!, StringComparison.OrdinalIgnoreCase))) res.Add(e);
            }
        return res;
    }

    /// <summary>Трие намереното (с презаписване, ако secure). Връща колко са изтрити.</summary>
    public static int Clean(IEnumerable<string> docNames, bool secure, IEnumerable<string>? folders = null)
    {
        int n = 0;
        foreach (var e in Find(docNames, folders))
        {
            try
            {
                if (Directory.Exists(e)) { SecureDelete.Directory(e, secure); n++; }
                else if (File.Exists(e)) { SecureDelete.File(e, secure); n++; }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return n;
    }
}

/// <summary>Изтриване, по избор с презаписване със случайни данни (на SSD не е гарантирано).</summary>
public static class SecureDelete
{
    public static void File(string path, bool overwrite)
    {
        if (overwrite)
        {
            var attr = System.IO.File.GetAttributes(path);
            if (attr.HasFlag(FileAttributes.ReadOnly)) System.IO.File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.WriteThrough))
            {
                long len = fs.Length;
                var buf = new byte[Math.Min(len, 1 << 20)];
                for (long done = 0; done < len;)
                {
                    int n = (int)Math.Min(buf.Length, len - done);
                    RandomNumberGenerator.Fill(buf.AsSpan(0, n));
                    fs.Write(buf, 0, n);
                    done += n;
                }
                fs.Flush(true);
            }
        }
        System.IO.File.Delete(path);
    }

    public static void Directory(string path, bool overwrite)
    {
        foreach (var f in System.IO.Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToList())
            File(f, overwrite);
        System.IO.Directory.Delete(path, recursive: true);
    }
}

/// <summary>Кошчето на Windows: изпразване, по избор със сигурно изтриване (презаписване) преди това.</summary>
public static class RecycleBin
{
    /// <summary>Папките на кошчето на текущия потребител на всички фиксирани дискове.</summary>
    public static IEnumerable<string> UserBinFolders()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (sid == null) yield break;
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var p = Path.Combine(d.RootDirectory.FullName, "$Recycle.Bin", sid);
            if (System.IO.Directory.Exists(p)) yield return p;
        }
    }

    /// <summary>
    /// Презаписва и трие съдържанието ($R…) И описанията ($I… – там са оригиналното име, пътят и датата
    /// на изтриване). ПОПРАВЕНО след теста на живо (28.11.2026): без $I след презаписването на $R
    /// Windows вече не ги вижда като елементи на кошчето и не ги маха – оставаха като следа.
    /// Връща броя изтрити елементи ($R).
    /// </summary>
    public static int Wipe(IEnumerable<string>? binFolders = null)
    {
        int n = 0;
        foreach (var bin in binFolders ?? UserBinFolders())
            foreach (var e in System.IO.Directory.EnumerateFileSystemEntries(bin, "$*")
                         .Where(x => { var nm = Path.GetFileName(x); return nm.StartsWith("$R") || nm.StartsWith("$I"); }).ToList())
            {
                try
                {
                    if (System.IO.Directory.Exists(e)) SecureDelete.Directory(e, true);
                    else SecureDelete.File(e, true);
                    if (Path.GetFileName(e).StartsWith("$R")) n++;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        return n;
    }

    /// <summary>Изпразва кошчето на всички дискове без въпроси, звук и прозорец.</summary>
    public static void Empty(bool secure)
    {
        if (secure) Wipe();
        SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4); // NOCONFIRMATION | NOPROGRESSUI | NOSOUND
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
}
