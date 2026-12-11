using MaxaWipe.Cleanup;
using Microsoft.Win32;

namespace MaxaWipe.Tests;

/// <summary>Миниатюри – с пробен ключ в регистъра и пробна папка (истинските настройки и кеш не се пипат).</summary>
public class ThumbnailTests : IDisposable
{
    private readonly string _reg = @"Software\MaxaWipeTest_" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _dir = Path.Combine(SkeletonTests.FindRepoRoot(), "test-sandbox", "thumb_" + Guid.NewGuid().ToString("N")[..6]);

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_reg, false);
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    // Тестовете за ThumbnailPolicy са само в MaxaVault.

    [Fact]
    public void CacheCleaner_DeletesOnlyThumbAndIconCache()
    {
        Directory.CreateDirectory(_dir);
        foreach (var n in new[] { "thumbcache_96.db", "thumbcache_idx.db", "iconcache_32.db", "drug-fail.db", "ExplorerStartupLog.etl" })
            File.WriteAllText(Path.Combine(_dir, n), "пробно");
        var r = ThumbnailCacheCleaner.Clean(_dir);
        Assert.Equal(3, r.Deleted);
        Assert.True(File.Exists(Path.Combine(_dir, "drug-fail.db")));
        Assert.True(File.Exists(Path.Combine(_dir, "ExplorerStartupLog.etl")));
        Assert.False(File.Exists(Path.Combine(_dir, "thumbcache_96.db")));
    }

    [Fact]
    public void CacheCleaner_LockedFile_IsNotLost()
    {
        Directory.CreateDirectory(_dir);
        var f = Path.Combine(_dir, "thumbcache_256.db");
        File.WriteAllText(f, "пробно");
        using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r = ThumbnailCacheCleaner.Clean(_dir);
            Assert.Equal(0, r.Deleted);
            Assert.Equal(1, r.ScheduledForReboot + r.Failed); // без админ права – Failed; с админ права – за рестарт
        }
    }
}
