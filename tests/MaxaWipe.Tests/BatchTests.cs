using System.Text;
using MaxaWipe.Cleanup;
using MaxaWipe.Core.Programs;
using MaxaWipe.Core.Uninstall;
using Microsoft.Win32;

namespace MaxaWipe.Tests;

/// <summary>Групови действия (стъпка 5): тихо деинсталиране, опашка, следи от използването – САМО с пробни данни.</summary>
public class BatchTests : IDisposable
{
    private readonly string _reg = @"Software\MaxaWipeTest_" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _dir = Path.Combine(SkeletonTests.FindRepoRoot(), "test-sandbox", "batch_" + Guid.NewGuid().ToString("N")[..8]);
    private static readonly RegistryKey HKCU = Registry.CurrentUser;

    public BatchTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        HKCU.DeleteSubKeyTree(_reg, false);
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static InstalledProgram P(string name, string uninstall = "", bool msi = false, string quiet = "", string id = "User:x") =>
        new() { Id = id, Name = name, UninstallString = uninstall, IsMsi = msi, QuietUninstallString = quiet };

    // ---- Тихо деинсталиране ----

    [Fact]
    public void Silent_QuietStringWins()
    {
        var c = SilentUninstall.Command(P("A", @"C:\A\un.exe", quiet: "\"C:\\A\\un.exe\" /quiet"), _ => null)!.Value;
        Assert.Equal((@"C:\A\un.exe", "/quiet"), c);
    }

    [Fact]
    public void Silent_Msi_Qn()
    {
        var c = SilentUninstall.Command(P("M", "MsiExec.exe /I{12345678-1234-1234-1234-123456789012}", msi: true), _ => null)!.Value;
        Assert.Equal("/x {12345678-1234-1234-1234-123456789012} /qn /norestart", c.Args);
    }

    [Fact]
    public void Silent_InnoAndNsis_ByFileContent_NotJustName()
    {
        byte[] inno = [.. "MZ...Inno Setup Setup Data..."u8];
        byte[] nsis = [.. "MZ...NullsoftInst..."u8];
        byte[] other = [.. "MZ...нещо друго..."u8];
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
            SilentUninstall.Command(P("I", @"""C:\I\unins000.exe"""), _ => inno)!.Value.Args);
        Assert.Equal("/S", SilentUninstall.Command(P("N", @"C:\N\uninst.exe"), _ => nsis)!.Value.Args);
        // Името е като на Inno, но файлът не е – не се пуска „тихо“ на сляпо.
        Assert.Null(SilentUninstall.Command(P("X", @"C:\X\unins000.exe"), _ => other));
        Assert.Null(SilentUninstall.Command(P("Y", @"C:\Y\setup.exe /uninstall"), _ => other));
        Assert.True(SilentUninstall.IsRebootCode(3010));
        Assert.True(SilentUninstall.IsRebootCode(1641));
        Assert.False(SilentUninstall.IsRebootCode(0));
    }

    // ---- Опашката ----

    [Fact]
    public async Task Queue_ContinuesAfterFailure_CollectsForceAndReboot()
    {
        var calls = new List<string>();
        var q = new BatchQueue([P("A"), P("B"), P("C")], (p, _, silent) =>
        {
            calls.Add(p.Name + (silent ? ":тихо" : ""));
            return Task.FromResult(p.Name switch
            {
                "A" => new UninstallRun(UninstallerOutcome.Removed, true, true),
                "B" => new UninstallRun(UninstallerOutcome.NoUninstaller, false, false),
                _ => new UninstallRun(UninstallerOutcome.Removed, false, false),
            });
        });
        await q.RunAsync(silent: true, () => CancellationToken.None);
        Assert.Equal(["A:тихо", "B:тихо", "C:тихо"], calls);
        Assert.Equal(["A", "C"], q.Removed.Select(i => i.Program.Name));
        Assert.Equal(["B"], q.NeedForce.Select(i => i.Program.Name));
        Assert.True(q.Items[0].Reboot);
    }

    [Fact]
    public async Task Queue_Cancel_StopsAfterCurrent()
    {
        BatchQueue? q = null;
        q = new BatchQueue([P("A"), P("B"), P("C")], (p, _, _) =>
        {
            if (p.Name == "A") q!.Cancel(); // „Отказ“ натиснат, докато A работи
            return Task.FromResult(new UninstallRun(UninstallerOutcome.Removed, false, false));
        });
        await q.RunAsync(false, () => CancellationToken.None);
        Assert.Equal(BatchState.Removed, q.Items[0].State);     // текущата довършва
        Assert.Equal(BatchState.Skipped, q.Items[1].State);
        Assert.Equal(BatchState.Skipped, q.Items[2].State);
    }

    // ---- Следи от използването ----

    private sealed class FakeFirewall : IFirewall
    {
        public List<(string, string)> Rules = [];
        public List<string> Deleted = [];
        public IEnumerable<(string Rule, string App)> List() => Rules;
        public void DeleteForProgram(string appPath) => Deleted.Add(appPath);
    }

    [Fact]
    public void UsageTraces_AllKinds_OnlyThisProgram()
    {
        var app = Path.Combine(_dir, "Program Files", "Proba Soft", "ProbaApp");
        var other = Path.Combine(_dir, "Program Files", "Proba Soft", "Druga");
        var pf = Directory.CreateDirectory(Path.Combine(_dir, "Prefetch")).FullName;
        var auto = Directory.CreateDirectory(Path.Combine(_dir, "Auto")).FullName;
        var custom = Directory.CreateDirectory(Path.Combine(_dir, "Custom")).FullName;
        File.WriteAllText(Path.Combine(pf, "PROBAAPP.EXE-1A2B3C4D.pf"), "x");
        File.WriteAllText(Path.Combine(pf, "DRUGA.EXE-11111111.pf"), "x");
        File.WriteAllBytes(Path.Combine(custom, "a.customDestinations-ms"), Encoding.Unicode.GetBytes($"задача {app}\\ProbaApp.exe /new"));
        File.WriteAllBytes(Path.Combine(auto, "b.automaticDestinations-ms"), Encoding.Unicode.GetBytes($"{app}\\docs\\x.txt"));
        File.WriteAllBytes(Path.Combine(auto, "c.automaticDestinations-ms"), Encoding.Unicode.GetBytes($"{other}\\y.txt"));

        string cu = $@"{_reg}\CU\", lm = $@"{_reg}\LM\";
        var known = "{6D809377-6AF0-444B-8957-A3773F02200E}";
        using (var k = HKCU.CreateSubKey($@"{cu}Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{{CEBFF5CD}}\Count")!)
        {
            k.SetValue(UsageTraceFinder.Rot13($@"{known}\Proba Soft\ProbaApp\ProbaApp.exe"), new byte[72], RegistryValueKind.Binary);
            k.SetValue(UsageTraceFinder.Rot13($@"{other}\Druga.exe"), new byte[72], RegistryValueKind.Binary);
        }
        using (var k = HKCU.CreateSubKey($@"{cu}Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache")!)
        {
            k.SetValue($@"{app}\ProbaApp.exe.FriendlyAppName", "ProbaApp");
            k.SetValue($@"{app}\ProbaApp.exe.ApplicationCompany", "Proba Soft");
            k.SetValue($@"{other}\Druga.exe.FriendlyAppName", "Druga");
        }
        using (var k = HKCU.CreateSubKey($@"{cu}Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store")!)
            k.SetValue($@"{app}\ProbaApp.exe", new byte[8], RegistryValueKind.Binary);
        using (var k = HKCU.CreateSubKey($@"{lm}Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers")!)
            k.SetValue($@"{app}\ProbaApp.exe", "~ RUNASADMIN");
        var fw = new FakeFirewall();
        fw.Rules.Add(("r1", $@"{app}\ProbaApp.exe")); fw.Rules.Add(("r2", $@"{app}\ProbaApp.exe")); fw.Rules.Add(("r3", $@"{other}\Druga.exe"));

        var env = new UsageTraceEnvironment
        {
            CurrentUser = HKCU, Machine = HKCU, CuPrefix = cu, LmPrefix = lm,
            PrefetchDir = pf, AutoDestDir = auto, CustomDestDir = custom, Firewall = fw,
            KnownFolders = new Dictionary<string, string> { [known] = Path.Combine(_dir, "Program Files") },
        };
        var items = new UsageTraceFinder(env).Find(app, ["ProbaApp.exe"]);

        Assert.Single(items, i => i.Location == "Prefetch");
        Assert.Single(items, i => i.Location == "UserAssist");
        Assert.Equal(2, items.Count(i => i.Location == "MUICache"));
        Assert.Single(items, i => i.Location == "Compatibility Assistant");
        Assert.Single(items, i => i.Location.Contains("Layers (HKLM)"));
        Assert.Single(items, i => i.Location.StartsWith("Jump List (задачите") && i.Recommended);
        Assert.Single(items, i => i.Location.StartsWith("Jump List (файлове") && !i.Recommended);
        Assert.Single(items, i => i.Location == "Защитна стена");

        TraceCleaner.Execute(items.Where(i => i.Recommended));
        Assert.False(File.Exists(Path.Combine(pf, "PROBAAPP.EXE-1A2B3C4D.pf")));
        Assert.True(File.Exists(Path.Combine(pf, "DRUGA.EXE-11111111.pf")));
        Assert.True(File.Exists(Path.Combine(auto, "b.automaticDestinations-ms"))); // съмнителното – не е пипано
        Assert.Equal([$@"{app}\ProbaApp.exe"], fw.Deleted);
        using (var k = HKCU.OpenSubKey($@"{cu}Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{{CEBFF5CD}}\Count")!)
            Assert.Single(k.GetValueNames()); // остава само Druga
        using (var k = HKCU.OpenSubKey($@"{cu}Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache")!)
            Assert.Equal([$@"{other}\Druga.exe.FriendlyAppName"], k.GetValueNames());
    }

    [Fact]
    public void Rot13_RoundTrip()
    {
        Assert.Equal("Cebon", UsageTraceFinder.Rot13("Proba"));
        Assert.Equal(@"C:\Ab\ж.exe", UsageTraceFinder.Rot13(UsageTraceFinder.Rot13(@"C:\Ab\ж.exe")));
    }
}
