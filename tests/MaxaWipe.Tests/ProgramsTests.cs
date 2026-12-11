using MaxaWipe.Cleanup;
using MaxaWipe.Core.Programs;
using Microsoft.Win32;
using Xunit.Abstractions;

namespace MaxaWipe.Tests;

/// <summary>Инсталирани програми и данните им – САМО с пробен регистър и пробни папки.</summary>
public class ProgramsTests(ITestOutputHelper log) : IDisposable
{
    private readonly string _reg = @"Software\MaxaWipeTest_" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _dir = Path.Combine(SkeletonTests.FindRepoRoot(), "test-sandbox", "prog_" + Guid.NewGuid().ToString("N")[..8]);
    private static readonly RegistryKey HKCU = Registry.CurrentUser;

    public void Dispose()
    {
        HKCU.DeleteSubKeyTree(_reg, false);
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private void Prog(string key, params (string Name, object Value)[] values)
    {
        using var k = HKCU.CreateSubKey($@"{_reg}\Uninstall\{key}")!;
        foreach (var (n, v) in values) k.SetValue(n, v);
    }

    private List<InstalledProgram> Read() =>
        InstalledPrograms.ReadRegistry([(HKCU, $@"{_reg}\Uninstall", ProgramSource.User)]);

    [Fact]
    public void Registry_SameRulesAsProgramsAndFeatures()
    {
        Prog("Good", ("DisplayName", "Добра програма"), ("Publisher", "Проба ООД"), ("DisplayVersion", "1.2"),
            ("UninstallString", @"C:\p\uninst.exe"), ("EstimatedSize", 2048), ("InstallDate", "20261128"), ("InstallLocation", "\"C:\\p\""));
        Prog("{MSI-GUID}", ("DisplayName", "MSI програма"), ("WindowsInstaller", 1));
        Prog("Sys", ("DisplayName", "Системен компонент"), ("UninstallString", "x"), ("SystemComponent", 1));
        Prog("KB123", ("DisplayName", "Обновление"), ("UninstallString", "x"), ("ParentKeyName", "Office"));
        Prog("Hotfix", ("DisplayName", "Поправка"), ("UninstallString", "x"), ("ReleaseType", "Hotfix"));
        Prog("NoName", ("UninstallString", "x"));
        Prog("NoUninstall", ("DisplayName", "Без деинсталатор"));
        Prog("Dup", ("DisplayName", "Добра програма"), ("DisplayVersion", "1.2"), ("UninstallString", "y")); // същото име+версия

        var list = Read();
        Assert.Equal(["MSI програма", "Добра програма"], list.Select(p => p.Name).Order(StringComparer.Ordinal));
        var good = list.Single(p => p.Name == "Добра програма");
        Assert.Equal(2048 * 1024L, good.EstimatedSize);
        Assert.Equal(new DateTime(2026, 11, 28), good.InstallDate);
        Assert.Equal(@"C:\p", good.InstallLocation);
        Assert.True(list.Single(p => p.Name == "MSI програма").IsMsi);
    }

    [Fact]
    public void NameVariants_StripVersionArchAndPublisher()
    {
        Assert.Contains("Firefox", ProgramDataScanner.NameVariants("Mozilla Firefox (x64 bg)", "Mozilla"));
        Assert.Contains("Mozilla Firefox", ProgramDataScanner.NameVariants("Mozilla Firefox (x64 bg)", "Mozilla"));
        Assert.Equal("7-Zip", ProgramDataScanner.NameVariants("7-Zip 23.01 (x64)", "Igor Pavlov")[0]);
        // Inno Setup записва „Име version 1.0“ (открито в Sandbox).
        Assert.Equal("ProbaApp", ProgramDataScanner.NameVariants("ProbaApp version 1.0", "Proba Soft Ltd.")[0]);
        Assert.Equal("Програма", ProgramDataScanner.NameVariants("Програма версия 2.3", "")[0]);
        Assert.Contains("Chrome", ProgramDataScanner.NameVariants("Google Chrome", "Google LLC"));
        Assert.Equal(["Google"], ProgramDataScanner.PublisherVariants("Google LLC"));
        Assert.Equal("Mozilla", ProgramDataScanner.PublisherVariants("Mozilla Corporation")[0]);
        // Само името на издателя / общи имена не са „папка на програмата“.
        Assert.Empty(ProgramDataScanner.NameVariants("Microsoft", "Microsoft Corporation"));
    }

    private string Root(string name) { var d = Path.Combine(_dir, name); Directory.CreateDirectory(d); return d; }
    private static void File1(string path, string text = "данни")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void Scanner_FindsOnlyCacheLogsCrash_OfThisProgram_KeepsSettings()
    {
        var local = Root("Local");
        var roaming = Root("Roaming");
        // Програмата: Local\Proba Soft\Falshiva\…  и  Roaming\Falshiva\…
        File1(Path.Combine(local, "Proba Soft", "Falshiva", "Cache", "a.bin"), "12345");
        File1(Path.Combine(local, "Proba Soft", "Falshiva", "User Data", "Default", "Code Cache", "js", "b.bin"), "123");
        File1(Path.Combine(local, "Proba Soft", "Falshiva", "settings.ini"), "настройки");
        File1(Path.Combine(local, "Proba Soft", "Falshiva", "Logs", "x.log"));
        File1(Path.Combine(roaming, "Falshiva", "Crashpad", "reports", "r.dmp"));
        File1(Path.Combine(roaming, "Falshiva", "profile.json"), "профил");
        Directory.CreateDirectory(Path.Combine(roaming, "Falshiva", "Temp")); // празна – не се показва
        // Друга програма на същия издател – НЕ е наша.
        File1(Path.Combine(local, "Proba Soft", "Drugа", "Cache", "c.bin"));
        File1(Path.Combine(local, "Proba Soft", "Cache", "obsht.bin")); // кеш на издателя – не е наш

        var scanner = new ProgramDataScanner([local, roaming], Path.Combine(_dir, "Packages"));
        var p = new ProgramRef("Falshiva 2.1 (x64)", "Proba Soft Ltd.");
        var folders = scanner.ProgramFolders(p);
        Assert.Equal(2, folders.Count);
        var found = scanner.Find(p, TraceContext.ForAll());
        foreach (var (i, k) in found) log.WriteLine($"{k}: {i.Detail} ({i.Size})");
        Assert.Equal(4, found.Count);
        Assert.Equal(2, found.Count(f => f.Kind == ProgramDataKind.Cache));
        Assert.Single(found, f => f.Kind == ProgramDataKind.Logs);
        Assert.Single(found, f => f.Kind == ProgramDataKind.Crash);
        Assert.All(found, f => Assert.True(f.Item.Recommended));

        var r = TraceCleaner.Execute(found.Select(f => f.Item));
        Assert.Equal(4, r.Removed);
        Assert.Equal(5 + 3 + 10 + 10, r.FreedBytes); // a.bin, b.bin, x.log и r.dmp („данни“ = 10 байта в UTF-8)
        // Съдържанието е изтрито, папките и настройките – остават.
        Assert.True(Directory.Exists(Path.Combine(local, "Proba Soft", "Falshiva", "Cache")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(local, "Proba Soft", "Falshiva", "Cache")));
        Assert.False(File.Exists(Path.Combine(local, "Proba Soft", "Falshiva", "Logs", "x.log")));
        Assert.True(File.Exists(Path.Combine(local, "Proba Soft", "Falshiva", "settings.ini")));
        Assert.True(File.Exists(Path.Combine(roaming, "Falshiva", "profile.json")));
        Assert.True(File.Exists(Path.Combine(local, "Proba Soft", "Drugа", "Cache", "c.bin")));
        Assert.True(File.Exists(Path.Combine(local, "Proba Soft", "Cache", "obsht.bin")));
    }

    [Fact]
    public void Scanner_RunningProgram_Unchecked()
    {
        var local = Root("Local2");
        File1(Path.Combine(local, "Falshiva", "Cache", "a.bin"));
        var found = new ProgramDataScanner([local], Path.Combine(_dir, "Packages")).Find(new ProgramRef("Falshiva", ""), TraceContext.ForAll(), running: true);
        Assert.False(Assert.Single(found).Item.Recommended);
    }

    [Fact]
    public void Scanner_PublisherOnlyName_FindsNothing()
    {
        var local = Root("Local3");
        File1(Path.Combine(local, "Microsoft", "Cache", "a.bin"));
        File1(Path.Combine(local, "Microsoft", "Something", "Cache", "b.bin"));
        var found = new ProgramDataScanner([local], Path.Combine(_dir, "Packages"))
            .Find(new ProgramRef("Microsoft", "Microsoft Corporation"), TraceContext.ForAll());
        Assert.Empty(found);
    }

    [Fact]
    public void Scanner_JunctionInsideProgramFolder_NotFollowed()
    {
        var local = Root("Local4");
        var other = Root("Drugo");
        File1(Path.Combine(other, "Cache", "vazhno.bin"));
        Directory.CreateDirectory(Path.Combine(local, "Falshiva"));
        var link = Path.Combine(local, "Falshiva", "vrazka");
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{other}\"")
            { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
        try
        {
            var found = new ProgramDataScanner([local], Path.Combine(_dir, "Packages")).Find(new ProgramRef("Falshiva", ""), TraceContext.ForAll());
            Assert.Empty(found);
        }
        finally { Directory.Delete(link, false); }
    }

    [Fact]
    public void Scanner_StoreApp_OnlyTempFolders()
    {
        var pk = Root("Packages");
        var pkg = Path.Combine(pk, "Proba.App_8wekyb3d8bbwe");
        File1(Path.Combine(pkg, "TempState", "t.tmp"));
        File1(Path.Combine(pkg, "AC", "INetCache", "x.dat"));
        File1(Path.Combine(pkg, "LocalState", "settings.dat")); // данни – не се пипат
        File1(Path.Combine(pkg, "LocalCache", "c.dat"));        // може да са данни – не се пипат
        var found = new ProgramDataScanner([], pk).Find(new ProgramRef("Проба", "", "", "Proba.App_8wekyb3d8bbwe"), TraceContext.ForAll());
        Assert.Equal(2, found.Count);
        TraceCleaner.Execute(found.Select(f => f.Item));
        Assert.True(File.Exists(Path.Combine(pkg, "LocalState", "settings.dat")));
        Assert.True(File.Exists(Path.Combine(pkg, "LocalCache", "c.dat")));
        Assert.False(File.Exists(Path.Combine(pkg, "TempState", "t.tmp")));
    }

    [Trait("Category", "DryRun")]
    [Fact]
    public void ListProgramsOnThisComputer_ReadOnly()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var store = StoreApps.Read();
        log.WriteLine($"Store: {store.Count}, {sw.ElapsedMilliseconds} ms");
        sw.Restart();
        var all = InstalledPrograms.ReadAll();
        log.WriteLine($"Програми: {all.Count} (Store: {all.Count(p => p.IsStore)}), {sw.ElapsedMilliseconds} ms");
        var scanner = new ProgramDataScanner();
        long total = 0;
        foreach (var p in all)
        {
            var f = scanner.Find(new ProgramRef(p.Name, p.Publisher, p.InstallLocation, p.PackageFamilyName), TraceContext.ForAll());
            long s = f.Sum(x => x.Item.Size);
            total += s;
            if (f.Count > 0)
                log.WriteLine($"{p.Name} | {p.Publisher} | {string.Join(", ", f.GroupBy(x => x.Kind).Select(g => $"{g.Key} {g.Sum(x => x.Item.Size) / 1048576.0:0.0} МБ"))}");
        }
        log.WriteLine($"Общо за почистване: {total / 1048576.0:0.0} МБ, {sw.ElapsedMilliseconds} ms");
    }
}
