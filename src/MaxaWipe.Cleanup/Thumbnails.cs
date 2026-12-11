using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MaxaWipe.Cleanup;

// MaxaWipe: ThumbnailPolicy (без миниатюри, докато е отворен контейнер) е само в MaxaVault – тук не е нужна.

/// <summary>
/// Почистване (резерва): изтрива ЦЕЛИЯ кеш на миниатюрите и иконите на Windows
/// (thumbcache_*.db, iconcache_*.db – Windows си го прави наново). Файловете, които Explorer
/// държи, се маркират за изтриване при следващото пускане на Windows (иска админ права).
/// На SSD изтриването не е гарантирано – затова предпазването е по-важното.
/// </summary>
public static class ThumbnailCacheCleaner
{
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer");

    public sealed record Result(int Deleted, int ScheduledForReboot, int Failed);

    public static Result Clean(string? folder = null)
    {
        folder ??= DefaultFolder;
        int deleted = 0, scheduled = 0, failed = 0;
        if (!Directory.Exists(folder)) return new Result(0, 0, 0);
        foreach (var f in Directory.EnumerateFiles(folder, "*.db")
                     .Where(p => { var n = Path.GetFileName(p); return n.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase)
                                                                    || n.StartsWith("iconcache_", StringComparison.OrdinalIgnoreCase); }).ToList())
        {
            try { File.Delete(f); deleted++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (MoveFileEx(f, null, 0x4 /* MOVEFILE_DELAY_UNTIL_REBOOT */)) scheduled++;
                else failed++;
            }
        }
        return new Result(deleted, scheduled, failed);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string? newName, int flags);
}
