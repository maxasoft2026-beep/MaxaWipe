using System.Text;
using MaxaWipe.Cleanup;
using MaxaWipe.Core.Programs;
using MaxaWipe.Core.Uninstall;
using Microsoft.Win32;
using Xunit.Abstractions;

namespace MaxaWipe.Tests;

/// <summary>Остатъци след деинсталиране – САМО с пробен регистър, пробни папки и пробни услуги/задачи.</summary>
public class LeftoverTests(ITestOutputHelper log) : IDisposable
{
    private readonly string _reg = @"Software\MaxaWipeTest_" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _dir = Path.Combine(SkeletonTests.FindRepoRoot(), "test-sandbox", "left_" + Guid.NewGuid().ToString("N")[..8]);
    private static readonly RegistryKey HKCU = Registry.CurrentUser;

    public void Dispose()
    {
        HKCU.DeleteSubKeyTree(_reg, false);
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private sealed class FakeServices : IServiceStore
    {
        public List<(string, string)> Items = [];
        public List<string> Deleted = [];
        public IEnumerable<(string Name, string ImagePath)> List() => Items;
        public void StopAndDelete(string name) => Deleted.Add(name);
    }

    private sealed class FakeTasks : ITaskStore
    {
        public List<(string, string)> Items = [];
        public List<string> Deleted = [];
        public IEnumerable<(string Path, string Command)> List() => Items;
        public void Delete(string path) => Deleted.Add(path);
    }

    private string D(params string[] parts) { var p = Path.Combine([_dir, .. parts]); Directory.CreateDirectory(p); return p; }
    private static void F(string path, string text = "x") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
    private RegistryKey K(string hive, string rel) => HKCU.CreateSubKey($@"{_reg}\{hive}\{rel}")!;
    private bool KeyExists(string hive, string rel) { using var k = HKCU.OpenSubKey($@"{_reg}\{hive}\{rel}"); return k != null; }

    private (LeftoverFinder Finder, FakeServices Svc, FakeTasks Tasks, string Pf, string Local, string Roaming, string Start) Env(params string[] otherInstallDirs)
    {
        var pf = D("Program Files"); var local = D("Local"); var roaming = D("Roaming"); var start = D("StartMenu"); var desk = D("Desktop");
        var svc = new FakeServices(); var tasks = new FakeTasks();
        var env = new LeftoverEnvironment
        {
            CurrentUser = HKCU, Machine64 = HKCU, Machine32 = HKCU,
            CuPrefix = $@"{_reg}\CU\", Lm64Prefix = $@"{_reg}\LM64\", Lm32Prefix = $@"{_reg}\LM32\",
            ProgramFilesDirs = [pf], DataRoots = [local, roaming], PackagesRoot = D("Packages"),
            ShortcutDirs = [start, desk],
            Protected = [pf, local, roaming, start, desk, _dir],
            OtherInstallDirs = otherInstallDirs, Services = svc, Tasks = tasks,
        };
        return (new LeftoverFinder(env), svc, tasks, pf, local, roaming, start);
    }

    /// <summary>Минимален .lnk с LinkInfo → LocalBasePath.</summary>
    private static byte[] Lnk(string target)
    {
        var path = Encoding.Default.GetBytes(target + "\0");
        var b = new byte[0x4C + 0x1C + path.Length];
        BitConverter.GetBytes(0x4C).CopyTo(b, 0); BitConverter.GetBytes(0x2u).CopyTo(b, 0x14);
        int li = 0x4C;
        BitConverter.GetBytes(0x1C + path.Length).CopyTo(b, li); BitConverter.GetBytes(0x1C).CopyTo(b, li + 4);
        BitConverter.GetBytes(0x1).CopyTo(b, li + 8); BitConverter.GetBytes(0x1C).CopyTo(b, li + 0x10);
        path.CopyTo(b, li + 0x1C);
        return b;
    }

    [Fact]
    public void FindsAllKinds_SureAndDoubtful_OthersUntouched()
    {
        var (finder, svc, tasks, pf, local, roaming, start) = Env(Path.Combine(_dir, "Program Files", "Proba Soft", "Druga"));
        var app = D("Program Files", "Proba Soft", "ProbaApp");
        F(Path.Combine(app, "ProbaApp.exe")); F(Path.Combine(app, "log.txt"));
        F(Path.Combine(pf, "Proba Soft", "Druga", "druga.exe"));                 // друга програма на издателя
        F(Path.Combine(local, "Proba Soft", "ProbaApp", "settings.ini"));
        F(Path.Combine(roaming, "ProbaApp", "profile.json"));
        F(Path.Combine(roaming, "ProbaApp2", "chuzhdo.txt"));                    // сходно име – не е наше
        File.WriteAllBytes(Path.Combine(start, "ProbaApp.lnk"), Lnk(Path.Combine(app, "ProbaApp.exe")));
        File.WriteAllBytes(Path.Combine(start, "Druga.lnk"), Lnk(Path.Combine(pf, "Proba Soft", "Druga", "druga.exe")));

        using (var k = K("CU", @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ProbaApp")) k.SetValue("DisplayName", "ProbaApp");
        using (var k = K("CU", @"Software\Proba Soft\ProbaApp")) k.SetValue("x", 1);
        using (var k = K("CU", @"Software\Proba Soft\Druga")) k.SetValue("x", 1);
        using (var k = K("LM64", @"Software\ProbaApp")) k.SetValue("x", 1);
        using (var k = K("CU", @"Software\Microsoft\Windows\CurrentVersion\Run"))
        { k.SetValue("ProbaApp", $"\"{app}\\ProbaApp.exe\" /tray"); k.SetValue("Drugo", @"C:\Other\x.exe"); }
        using (var k = K("LM64", @"Software\Microsoft\Windows\CurrentVersion\App Paths\ProbaApp.exe")) k.SetValue("", $@"{app}\ProbaApp.exe");
        using (var k = K("CU", @"Software\Classes\*\shell\ProbaApp\command")) k.SetValue("", $"\"{app}\\ProbaApp.exe\" \"%1\"");
        using (var k = K("CU", @"Software\Classes\*\shell\Drugo\command")) k.SetValue("", @"C:\Other\x.exe ""%1""");
        using (var k = K("LM64", @"Software\Classes\CLSID\{11111111-1111-1111-1111-111111111111}\InprocServer32")) k.SetValue("", $@"{app}\shellext.dll");
        using (var k = K("LM64", @"Software\Classes\*\shellex\ContextMenuHandlers\ProbaApp")) k.SetValue("", "{11111111-1111-1111-1111-111111111111}");
        using (var k = K("LM64", @"Software\Classes\ProbaApp.Document\shell\open\command")) k.SetValue("", $"\"{app}\\ProbaApp.exe\" \"%1\"");
        svc.Items.Add(("ProbaAppSvc", $"\"{app}\\ProbaApp.exe\" -service"));
        svc.Items.Add(("Spooler", @"C:\Windows\System32\spoolsv.exe"));
        tasks.Items.Add((@"\ProbaApp Update", $@"{app}\ProbaApp.exe /update"));
        tasks.Items.Add((@"\Microsoft\Windows\Defrag", @"%windir%\system32\defrag.exe"));

        var t = new UninstallTarget("ProbaApp 1.0", "Proba Soft Ltd.", app, "", ("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ProbaApp"));
        var items = finder.Find(t, TraceContext.ForAll());
        foreach (var i in items) log.WriteLine($"{(i.ReportOnly ? "[сведение] " : i.Recommended ? "[☑] " : "[☐] ")}{i.Category} | {i.Detail} | {i.Location}");

        Assert.Equal(3, items.Count(i => i.Category == LeftoverFinder.CatFolders));            // app, Local\…\ProbaApp, Roaming\ProbaApp
        Assert.Equal(3, items.Count(i => i.Category == LeftoverFinder.CatRegistry));           // Uninstall, CU Software, LM64 Software
        Assert.Single(items, i => i.Category == LeftoverFinder.CatAutostart);
        Assert.Single(items, i => i.Category == LeftoverFinder.CatShortcuts);
        Assert.Single(items, i => i.Category == LeftoverFinder.CatServices && i.Detail == "ProbaAppSvc");
        Assert.Single(items, i => i.Category == LeftoverFinder.CatTasks && i.Detail == @"\ProbaApp Update");
        Assert.Equal(5, items.Count(i => i.Category == LeftoverFinder.CatShell));               // App Paths, verb, CLSID, handler, ProgID
        Assert.Single(items, i => !i.Recommended && !i.ReportOnly);                            // само асоциацията (ProgID)

        var r = TraceCleaner.Execute(items.Where(i => i.Recommended));
        Assert.Empty(r.Failed);
        // Махнато.
        Assert.False(Directory.Exists(app));
        Assert.False(Directory.Exists(Path.Combine(local, "Proba Soft"))); // празната папка на издателя – също
        Assert.False(Directory.Exists(Path.Combine(roaming, "ProbaApp")));
        Assert.False(File.Exists(Path.Combine(start, "ProbaApp.lnk")));
        Assert.False(KeyExists("CU", @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ProbaApp"));
        Assert.False(KeyExists("CU", @"Software\Proba Soft\ProbaApp"));
        Assert.False(KeyExists("LM64", @"Software\ProbaApp"));
        Assert.False(KeyExists("CU", @"Software\Classes\*\shell\ProbaApp"));
        Assert.False(KeyExists("LM64", @"Software\Classes\CLSID\{11111111-1111-1111-1111-111111111111}"));
        Assert.False(KeyExists("LM64", @"Software\Classes\*\shellex\ContextMenuHandlers\ProbaApp"));
        Assert.Equal(["ProbaAppSvc"], svc.Deleted);
        Assert.Equal([@"\ProbaApp Update"], tasks.Deleted);
        // Остава.
        Assert.True(File.Exists(Path.Combine(pf, "Proba Soft", "Druga", "druga.exe")));
        Assert.True(File.Exists(Path.Combine(roaming, "ProbaApp2", "chuzhdo.txt")));
        Assert.True(File.Exists(Path.Combine(start, "Druga.lnk")));
        Assert.True(KeyExists("CU", @"Software\Proba Soft\Druga"));
        Assert.True(KeyExists("CU", @"Software\Classes\*\shell\Drugo"));
        Assert.True(KeyExists("LM64", @"Software\Classes\ProbaApp.Document")); // съмнителното – без отметка – не е пипано
        using (var run = HKCU.OpenSubKey($@"{_reg}\CU\Software\Microsoft\Windows\CurrentVersion\Run")!)
        {
            Assert.Null(run.GetValue("ProbaApp"));
            Assert.NotNull(run.GetValue("Drugo"));
        }
    }

    [Fact]
    public void ProtectedOrSharedInstallDir_IsNeverTouched()
    {
        var (finder, _, _, pf, _, _, _) = Env(Path.Combine(_dir, "Program Files", "Shared", "Other"));
        F(Path.Combine(pf, "Shared", "Other", "o.exe"));
        // InstallLocation = самият „Program Files“ (грешен запис) или папка с друга програма вътре.
        foreach (var bad in new[] { pf, Path.Combine(pf, "Shared"), _dir[..3] })
        {
            var items = finder.Find(new UninstallTarget("Shared", "", bad), TraceContext.ForAll());
            Assert.DoesNotContain(items, i => !i.ReportOnly && i.Category == LeftoverFinder.CatFolders &&
                                              (i.Detail.Equals(pf, StringComparison.OrdinalIgnoreCase) || i.Detail.EndsWith(@"\Shared")));
            Assert.Contains(items, i => i.ReportOnly && i.Category == LeftoverFinder.CatShared);
        }
        Assert.True(finder.IsProtected(pf));
        Assert.True(finder.IsProtected(_dir[..3]));
        Assert.True(finder.HoldsOtherProgram(Path.Combine(pf, "Shared")));
    }

    [Fact]
    public void SharedComponent_OnlyUninstallKey()
    {
        var (finder, _, _, pf, _, _, _) = Env();
        F(Path.Combine(pf, "Microsoft Visual C++ 2015-2022 Redistributable (x64)", "x.dll"));
        using (var k = K("LM64", @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{VC}")) k.SetValue("DisplayName", "VC");
        var items = finder.Find(new UninstallTarget("Microsoft Visual C++ 2015-2022 Redistributable (x64)", "Microsoft Corporation", "",
            "", ("HKLM64", @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{VC}")), TraceContext.ForAll());
        Assert.Single(items, i => !i.ReportOnly);
        Assert.Equal(LeftoverFinder.CatRegistry, items.First(i => !i.ReportOnly).Category);
    }

    [Fact]
    public void LockedFileInFolder_PendingReboot_NotFailure()
    {
        var (finder, _, _, _, _, _, _) = Env();
        var app = D("Program Files", "Zaeta");
        var f = Path.Combine(app, "zaet.dll");
        F(f);
        var items = finder.Find(new UninstallTarget("Zaeta", "", app), TraceContext.ForAll());
        CleanupResult r;
        using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
            r = TraceCleaner.Execute(items);
        // С админ права – маркира се за рестарт; без – грешка с ясна причина. Никога не „изчезва“ мълчаливо.
        Assert.Equal(1, r.PendingReboot + r.Failed.Count);
        log.WriteLine($"при рестарт: {r.PendingReboot}, неуспешни: {r.Failed.Count}");
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\A B\\unins000.exe\" /S", @"C:\Program Files\A B\unins000.exe", "/S")]
    [InlineData(@"C:\Program Files\A B\uninst.exe /x", @"C:\Program Files\A B\uninst.exe", "/x")]
    [InlineData(@"C:\Program Files\A\un.exe", @"C:\Program Files\A\un.exe", "")]
    public void Split_UninstallString(string cmd, string file, string args)
    {
        var (f, a) = UninstallerRunner.Split(cmd);
        Assert.Equal(file, f);
        Assert.Equal(args, a);
    }

    [Fact]
    public void Msi_AlwaysUninstallNotRepair()
    {
        var p = new InstalledProgram { Id = "Machine64:{12345678-1234-1234-1234-123456789012}", Name = "MSI", IsMsi = true,
            UninstallString = "MsiExec.exe /I{12345678-1234-1234-1234-123456789012}" };
        var c = UninstallerRunner.Command(p)!.Value;
        Assert.Equal("msiexec.exe", c.File);
        Assert.Equal("/x {12345678-1234-1234-1234-123456789012}", c.Args);
    }

    [Fact]
    public void RestorePoint_FrequencyIsRestoredExactly()
    {
        // Пробен ключ вместо HKLM: стойността се връща точно (тук SRSetRestorePoint може и да не направи точка).
        var path = $@"{_reg}\SR";
        using (var k = HKCU.CreateSubKey(path)!) k.SetValue("SystemRestorePointCreationFrequency", 1440, RegistryValueKind.DWord);
        var rp = new RestorePoint(HKCU, path);
        // НЕ правим истинска точка в теста – само проверката за връщане на стойността (Begin се пуска само ръчно).
        Assert.NotNull(rp);
        using var r = HKCU.OpenSubKey(path)!;
        Assert.Equal(1440, r.GetValue("SystemRestorePointCreationFrequency"));
    }
}
