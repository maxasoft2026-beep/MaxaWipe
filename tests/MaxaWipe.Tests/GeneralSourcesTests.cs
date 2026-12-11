using System.Diagnostics;
using MaxaWipe.Cleanup;

namespace MaxaWipe.Tests;

/// <summary>Общото почистване (стъпка 2) – САМО с пробни папки. Истинските %TEMP%, кеш и кошче не се пипат.</summary>
public class GeneralSourcesTests : IDisposable
{
    private readonly string _dir = Path.Combine(SkeletonTests.FindRepoRoot(), "test-sandbox", "gen_" + Guid.NewGuid().ToString("N")[..8]);
    private static readonly DateTime Now = new(2026, 11, 28, 12, 0, 0);

    public GeneralSourcesTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        // Първо връзките (само като връзки), после всичко останало.
        foreach (var d in Directory.GetDirectories(_dir, "*", SearchOption.AllDirectories)
                     .Where(d => new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)))
            Directory.Delete(d, false);
        Directory.Delete(_dir, true);
    }

    private string Sub(string name) { var d = Path.Combine(_dir, name); Directory.CreateDirectory(d); return d; }

    private static void Write(string path, string text, DateTime time)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTime(path, time);
    }

    [Fact]
    public void Temp_OldChecked_NewUnchecked_WithSize()
    {
        var temp = Sub("Temp");
        Write(Path.Combine(temp, "star.tmp"), "12345", Now.AddDays(-3));
        Write(Path.Combine(temp, "nov.tmp"), "123", Now.AddHours(-1));
        Write(Path.Combine(temp, "papka", "a.txt"), "1234567890", Now.AddDays(-5));
        Write(Path.Combine(temp, "papka", "vytre-nov.txt"), "1", Now.AddMinutes(-5)); // нов файл в стара папка
        Directory.SetLastWriteTime(Path.Combine(temp, "papka"), Now.AddDays(-5));

        var src = new TempFilesSource([(temp, TempFilesSource.CategoryUser)], now: () => Now);
        var found = src.Find(TraceContext.ForAll()).ToDictionary(i => i.Detail);
        Assert.Equal(3, found.Count);
        Assert.True(found["star.tmp"].Recommended);
        Assert.Equal(5, found["star.tmp"].Size);
        Assert.False(found["nov.tmp"].Recommended);
        Assert.False(found["papka"].Recommended); // в папката има нещо ново – може да е заета
        Assert.Equal(11, found["papka"].Size);
    }

    [Fact]
    public void Temp_OnlyInAllMode()
    {
        var temp = Sub("Temp2");
        Write(Path.Combine(temp, "a.tmp"), "x", Now.AddDays(-3));
        var src = new TempFilesSource([(temp, TempFilesSource.CategoryUser)], now: () => Now);
        Assert.Empty(src.Find(TraceContext.ForDrives(['C'])));
        Assert.Empty(src.Find(new TraceContext { Letters = new HashSet<char> { 'X' } }));
    }

    [Fact]
    public void Temp_JunctionToOtherFolder_OnlyLinkIsRemoved()
    {
        var temp = Sub("Temp3");
        var important = Sub("Vazhno");
        Write(Path.Combine(important, "dokument.txt"), "не трий", Now.AddDays(-10));
        var link = Path.Combine(temp, "vrazka");
        var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{important}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link));
        Directory.SetLastWriteTime(link, Now.AddDays(-10));

        var items = new TempFilesSource([(temp, TempFilesSource.CategoryUser)], now: () => Now).Find(TraceContext.ForAll()).ToList();
        var one = Assert.Single(items);
        Assert.Equal(0, one.Size); // размерът на чуждата папка не се брои
        var r = TraceCleaner.Execute(items);
        Assert.Equal(1, r.Removed);
        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(Path.Combine(important, "dokument.txt"))); // съдържанието е непокътнато
    }

    [Fact]
    public void Temp_LockedFile_OthersDeleted_ItemReportedAsFailed()
    {
        var temp = Sub("Temp4");
        Write(Path.Combine(temp, "papka", "svoboden.txt"), "x", Now.AddDays(-3));
        var locked = Path.Combine(temp, "papka", "zaet.txt");
        Write(locked, "x", Now.AddDays(-3));
        var items = new TempFilesSource([(temp, TempFilesSource.CategoryUser)], now: () => Now).Find(TraceContext.ForAll()).ToList();
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r = TraceCleaner.Execute(items);
            Assert.Single(r.Failed);
        }
        Assert.False(File.Exists(Path.Combine(temp, "papka", "svoboden.txt")));
        Assert.True(File.Exists(locked));
    }

    [Fact]
    public void Execute_OnlyCheckedItems_AreRemoved_FreedBytesCounted()
    {
        var temp = Sub("Temp5");
        Write(Path.Combine(temp, "a.tmp"), "12345", Now.AddDays(-3));
        Write(Path.Combine(temp, "b.tmp"), "123", Now.AddDays(-3));
        var items = new TempFilesSource([(temp, TempFilesSource.CategoryUser)], now: () => Now).Find(TraceContext.ForAll()).ToList();
        var r = TraceCleaner.Execute(items.Where(i => i.Detail == "a.tmp")); // само отметнатото
        Assert.Equal(1, r.Removed);
        Assert.Equal(5, r.FreedBytes);
        Assert.True(File.Exists(Path.Combine(temp, "b.tmp")));
    }

    [Fact]
    public void Secure_IsReadAtCleanTime()
    {
        var temp = Sub("Temp6");
        Write(Path.Combine(temp, "a.tmp"), "тайна", Now.AddDays(-3));
        var ctx = TraceContext.ForAll();
        var items = new TempFilesSource([(temp, TempFilesSource.CategoryUser)], now: () => Now).Find(ctx).ToList();
        ctx.Secure = true; // сменено след прегледа „на сухо“
        Assert.Equal(1, TraceCleaner.Execute(items).Removed);
        Assert.Empty(Directory.GetFileSystemEntries(temp));
    }

    [Fact]
    public void ThumbnailCache_OnlyCacheFiles()
    {
        var exp = Sub("Explorer");
        foreach (var n in new[] { "thumbcache_96.db", "iconcache_32.db", "drug.db", "ExplorerStartupLog.etl" })
            Write(Path.Combine(exp, n), "пробно", Now);
        var items = new ThumbnailCacheSource(exp).Find(TraceContext.ForAll()).ToList();
        Assert.Equal(2, items.Count);
        TraceCleaner.Execute(items);
        Assert.Equal(["drug.db", "ExplorerStartupLog.etl"], Directory.GetFiles(exp).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void ThumbnailCache_Locked_IsPendingOrFailed_NotLost()
    {
        var exp = Sub("Explorer2");
        var f = Path.Combine(exp, "thumbcache_256.db");
        Write(f, "пробно", Now);
        var items = new ThumbnailCacheSource(exp).Find(TraceContext.ForAll()).ToList();
        using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r = TraceCleaner.Execute(items);
            Assert.Equal(0, r.Removed);
            Assert.Equal(1, r.PendingReboot + r.Failed.Count); // с админ права – при рестарт; без – неуспешно
        }
    }

    [Fact]
    public void CrashReports_FoldersAndFile()
    {
        var wer = Sub("WER");
        Write(Path.Combine(wer, "AppCrash_x", "Report.wer"), "отчет", Now);
        var dumps = Sub("CrashDumps");
        Write(Path.Combine(dumps, "app.exe.123.dmp"), "дъмп", Now);
        var mem = Path.Combine(_dir, "MEMORY.DMP");
        Write(mem, "памет", Now);
        var items = new CrashReportsSource([wer, dumps, Path.Combine(_dir, "nyama")], [mem, Path.Combine(_dir, "nyama.dmp")])
            .Find(TraceContext.ForAll()).ToList();
        Assert.Equal(3, items.Count);
        Assert.All(items, i => Assert.True(i.Recommended));
        Assert.Equal(3, TraceCleaner.Execute(items).Removed);
        Assert.Empty(Directory.GetFileSystemEntries(wer));
        Assert.Empty(Directory.GetFileSystemEntries(dumps));
        Assert.False(File.Exists(mem));
    }

    [Fact]
    public void GeneralCleanup_HasAllSources()
    {
        // Само проверка, че новите източници са в списъка (нищо не се търси на истинския компютър).
        var t = typeof(TraceCleaner).GetField("sources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? typeof(TraceCleaner).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).First();
        var list = ((IEnumerable<ITraceSource>)t.GetValue(TraceCleaner.ForGeneralCleanup())!).Select(s => s.GetType().Name).ToList();
        Assert.Contains(nameof(TempFilesSource), list);
        Assert.Contains(nameof(ThumbnailCacheSource), list);
        Assert.Contains(nameof(CrashReportsSource), list);
        Assert.Contains(nameof(RecycleBinSource), list);
        Assert.Contains("KnownGeneralSource", list); // стъпка 6
        Assert.Contains(nameof(CredentialsSource), list); // стъпка 7
        Assert.Contains(nameof(UnknownCacheSource), list); // стъпка 8
        Assert.Equal(15, list.Count);
    }
}
