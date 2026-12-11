using MaxaWipe.Cleanup;
using MaxaWipe.Cleanup.Known;

namespace MaxaWipe.Tests;

/// <summary>Търсачът на непознати кешове (стъпка 8) – САМО с пробни папки.</summary>
public class UnknownCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(SkeletonTests.FindRepoRoot(), "test-sandbox", "unknown_" + Guid.NewGuid().ToString("N")[..8]);
    private string Local => Path.Combine(_dir, "Local");
    private string Roaming => Path.Combine(_dir, "Roaming");

    public void Dispose()
    {
        // Връзките (junction) се махат като връзки, преди да се изтрие папката.
        foreach (var d in Directory.Exists(_dir) ? Directory.EnumerateDirectories(_dir, "*", SearchOption.AllDirectories).ToList() : [])
            if (Directory.Exists(d) && new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(d, false);
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static void F(string path, int size)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
    }

    private UnknownCacheSource Src(IEnumerable<string>? covered = null, long min = 1000) =>
        new([(Local, "Local"), (Roaming, "Roaming")], () => covered ?? [], min);

    private List<TraceItem> Find(UnknownCacheSource s) => s.Find(TraceContext.ForAll()).ToList();

    [Fact]
    public void Finds_unknown_cache_unchecked_with_info()
    {
        F(Path.Combine(Local, @"PortableApp\Cache\a.bin"), 5000);
        F(Path.Combine(Local, @"PortableApp\settings.ini"), 10);
        F(Path.Combine(Roaming, @"Vendor\Tool\GPUCache\b.bin"), 3000);

        var items = Find(Src());
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.False(i.Recommended));
        Assert.All(items, i => Assert.Equal(UnknownCacheSource.Category, i.Category));
        var a = Assert.Single(items, i => i.Detail == @"PortableApp\Cache");
        var info = Assert.IsType<UnknownCacheInfo>(a.Tag);
        Assert.Equal("Local", info.Root);
        Assert.Equal(5000, a.Size);
        Assert.Contains(items, i => i.Detail == @"Vendor\Tool\GPUCache");
        Assert.Empty(Src().Find(TraceContext.ForDrives(['C'])));
    }

    [Fact]
    public void Removes_only_contents_and_keeps_settings()
    {
        F(Path.Combine(Local, @"PortableApp\Cache\a.bin"), 5000);
        F(Path.Combine(Local, @"PortableApp\Cache\sub\b.bin"), 5000);
        F(Path.Combine(Local, @"PortableApp\settings.ini"), 10);
        F(Path.Combine(Local, @"Other\Cache\keep.bin"), 5000);

        var item = Assert.Single(Find(Src()), i => i.Detail == @"PortableApp\Cache");
        var r = TraceCleaner.Execute([item]);

        Assert.Equal(1, r.Removed);
        Assert.True(Directory.Exists(Path.Combine(Local, @"PortableApp\Cache")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(Local, @"PortableApp\Cache")));
        Assert.True(File.Exists(Path.Combine(Local, @"PortableApp\settings.ini")));
        Assert.True(File.Exists(Path.Combine(Local, @"Other\Cache\keep.bin")));
    }

    [Fact]
    public void Small_folders_are_not_shown()
    {
        F(Path.Combine(Local, @"Big\Cache\a.bin"), 2 * 1024 * 1024);
        F(Path.Combine(Local, @"Small\Cache\a.bin"), 100 * 1024);
        var items = Find(Src(min: UnknownCacheSource.DefaultMinSize));
        Assert.Equal(@"Big\Cache", Assert.Single(items).Detail);
    }

    [Fact]
    public void Covered_folders_are_skipped_but_a_covered_root_does_not_hide_everything()
    {
        F(Path.Combine(Local, @"Installed\Cache\a.bin"), 5000);
        F(Path.Combine(Local, @"Unknown\Cache\a.bin"), 5000);
        var items = Find(Src([Path.Combine(Local, "Installed"), Local, Roaming + "\\"]));
        Assert.Equal(@"Unknown\Cache", Assert.Single(items).Detail);
    }

    [Fact]
    public void System_store_temp_and_links_are_skipped()
    {
        F(Path.Combine(Local, @"Microsoft\Windows\Caches\a.bin"), 5000);
        F(Path.Combine(Local, @"Microsoft\SomeTool\Cache\a.bin"), 5000);
        F(Path.Combine(Local, @"Packages\App_123\AC\Temp\a.bin"), 5000);
        F(Path.Combine(Local, @"Temp\x\Cache\a.bin"), 5000);
        F(Path.Combine(Local, @"Programs\SomeApp\Cache\a.bin"), 5000);
        F(Path.Combine(Local, @"Dev\node_modules\pkg\cache\a.bin"), 5000);
        // Връзка към чужда папка с кеш – не се влиза.
        F(Path.Combine(_dir, @"Elsewhere\Cache\a.bin"), 5000);
        Directory.CreateDirectory(Path.Combine(Local, "LinkHolder"));
        var link = Path.Combine(Local, @"LinkHolder\link");
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/c mklink /J \"{link}\" \"{Path.Combine(_dir, "Elsewhere")}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(Path.Combine(link, "Cache")));

        Assert.Empty(Find(Src()));
    }

    [Fact]
    public void Top_level_folder_named_cache_is_not_taken_whole_and_nested_cache_is_counted_once()
    {
        // „Local\Temp“ се пропуска изцяло; „Local\Cache“ (папка на програма с такова име) не се взима цялата,
        // но кешът вътре в нея – да.
        F(Path.Combine(Local, @"Cache\Inner\GPUCache\a.bin"), 5000);
        F(Path.Combine(Local, @"App\Cache\Sub\Cache\a.bin"), 5000);
        var items = Find(Src());
        Assert.Equal(2, items.Count);
        Assert.Contains(items, i => i.Detail == @"Cache\Inner\GPUCache");
        Assert.Contains(items, i => i.Detail == @"App\Cache");
    }

    [Fact]
    public void Known_database_folders_are_covered()
    {
        var db = KnownDb.Parse("""
        { "programs": [
          { "id": "x", "name": "X", "match": ["X"], "roots": ["%TEMP%\\__mw_no_such_root__"],
            "items": [ { "category": "cache", "type": "dir-contents", "path": "%WINDIR%\\Temp" } ] }
        ] }
        """);
        var cov = UnknownCacheSource.KnownCovered(db).ToList();
        Assert.Contains(cov, c => c.Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), StringComparison.OrdinalIgnoreCase));
        _ = UnknownCacheSource.KnownCovered(KnownDb.Load()).ToList(); // истинската база се чете без грешка
    }
}

/// <summary>На сухо на този компютър: какво намира търсачът (място, папка, размер). НИЩО не се трие.</summary>
[Trait("Category", "DryRun")]
public class UnknownCacheDryRunTests(Xunit.Abstractions.ITestOutputHelper log)
{
    [Fact]
    public void List_unknown_caches_here()
    {
        using var m64 = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
        using var m32 = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32);
        using var cu = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Registry64);
        var programs = MaxaWipe.Core.Programs.InstalledPrograms.ReadRegistry([
            (m64, MaxaWipe.Core.Programs.InstalledPrograms.UninstallPath, MaxaWipe.Core.Programs.ProgramSource.Machine64),
            (m32, MaxaWipe.Core.Programs.InstalledPrograms.UninstallPath, MaxaWipe.Core.Programs.ProgramSource.Machine32),
            (cu, MaxaWipe.Core.Programs.InstalledPrograms.UninstallPath, MaxaWipe.Core.Programs.ProgramSource.User)]);
        var scanner = new ProgramDataScanner();
        var folders = programs.SelectMany(p => scanner.ProgramFolders(new ProgramRef(p.Name, p.Publisher, p.InstallLocation))).ToList();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var items = new UnknownCacheSource(covered: () => UnknownCacheSource.KnownCovered(KnownDb.Load()).Concat(folders))
            .Find(TraceContext.ForAll()).OrderByDescending(i => i.Size).ToList();
        log.WriteLine($"Непознати кешове: {items.Count}, общо {items.Sum(i => i.Size) / 1048576.0:0.0} МБ, търсене {sw.Elapsed.TotalSeconds:0.0} сек");
        foreach (var i in items)
            log.WriteLine($"  {i.Size / 1048576.0,8:0.0} МБ  {((UnknownCacheInfo)i.Tag!).Root,-11} {i.Detail}");
    }
}
