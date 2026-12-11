using System.Text;
using MaxaWipe.Cleanup;
using Microsoft.Win32;

namespace MaxaWipe.Tests;

/// <summary>
/// Почистване на следите – САМО с пробен регистър (HKCU\Software\MaxaWipeTest_…) и пробни папки.
/// Истинските следи на компютъра не се пипат.
/// </summary>
public class CleanupTests : IDisposable
{
    private readonly string _reg = @"Software\MaxaWipeTest_" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _dir;
    private static readonly RegistryKey HKCU = Registry.CurrentUser;
    private readonly TraceContext _ctx = new() { Letters = new HashSet<char> { 'X' }, MountedNow = new HashSet<char> { 'T' } };

    public CleanupTests()
    {
        _dir = Path.Combine(SkeletonTests.FindRepoRoot(), "test-sandbox", "clean_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    // Трият се само пробният ключ и пробната папка на този тест.
    public void Dispose()
    {
        HKCU.DeleteSubKeyTree(_reg, false);
        Directory.Delete(_dir, true);
    }

    private RegistryKey Key(string sub) => HKCU.CreateSubKey($@"{_reg}\{sub}")!;
    private static byte[] MruList(params uint[] idx) => idx.Append(0xFFFFFFFF).SelectMany(BitConverter.GetBytes).ToArray();
    private static uint[] ReadMru(RegistryKey k) =>
        Enumerable.Range(0, ((byte[])k.GetValue("MRUListEx")!).Length / 4)
            .Select(i => BitConverter.ToUInt32((byte[])k.GetValue("MRUListEx")!, i * 4)).ToArray();

    /// <summary>Shell item на диск: [размер][0x2F]["X:\"][нули].</summary>
    private static byte[] DriveItem(char l) => [0x19, 0x00, 0x2F, (byte)l, (byte)':', (byte)'\\', .. new byte[19]];

    [Fact]
    public void OfficeMru_RemovesOnlyContainer_AndRenumbers()
    {
        using (var k = Key(@"Office\16.0\Excel\File MRU"))
        {
            k.SetValue("Item 1", "[F00000000][T01D][O00000000]*C:\\Docs\\istinski.xlsx");
            k.SetValue("Item 2", "[F00000000][T01D][O00000000]*X:\\tajno.xlsx");
            k.SetValue("Item Metadata 2", "<Metadata/>");
            k.SetValue("Item 3", "[F00000000][T01D][O00000000]*D:\\drug.xlsx");
        }
        var src = new OfficeMruSource(HKCU, $@"{_reg}\Office");
        var found = src.Find(_ctx).ToList();
        Assert.Single(found);
        Assert.Equal(@"X:\tajno.xlsx", found[0].Detail);
        TraceCleaner.Execute(found);

        using var r = HKCU.OpenSubKey($@"{_reg}\Office\16.0\Excel\File MRU")!;
        Assert.EndsWith(@"C:\Docs\istinski.xlsx", (string)r.GetValue("Item 1")!);
        Assert.EndsWith(@"D:\drug.xlsx", (string)r.GetValue("Item 2")!);
        Assert.Null(r.GetValue("Item 3"));
        Assert.Null(r.GetValue("Item Metadata 2"));
    }

    [Fact]
    public void Explorer_TypedPaths_And_RunMru()
    {
        using (var k = Key(@"Explorer\TypedPaths")) { k.SetValue("url1", @"C:\Windows"); k.SetValue("url2", @"X:\Papka"); k.SetValue("url3", @"D:\"); }
        using (var k = Key(@"Explorer\RunMRU")) { k.SetValue("a", @"notepad\1"); k.SetValue("b", @"X:\program.exe\1"); k.SetValue("MRUList", "ba"); }
        var found = new ExplorerMruSource(HKCU, $@"{_reg}\Explorer").Find(_ctx).ToList();
        Assert.Equal(2, found.Count);
        TraceCleaner.Execute(found);

        using (var r = HKCU.OpenSubKey($@"{_reg}\Explorer\TypedPaths")!)
        {
            Assert.Equal(@"C:\Windows", r.GetValue("url1"));
            Assert.Equal(@"D:\", r.GetValue("url2"));
            Assert.Null(r.GetValue("url3"));
        }
        using (var r = HKCU.OpenSubKey($@"{_reg}\Explorer\RunMRU")!)
        {
            Assert.Null(r.GetValue("b"));
            Assert.Equal("a", r.GetValue("MRUList"));
        }
    }

    [Fact]
    public void DialogMru_RemovesPidlOfContainer_AndFixesOrder()
    {
        byte[] myComputer = [0x14, 0x00, 0x1F, 0x50, .. new byte[16]];
        using (var k = Key(@"ComDlg32\OpenSavePidlMRU\xlsx"))
        {
            k.SetValue("0", (byte[])[.. myComputer, .. DriveItem('C'), 0, 0], RegistryValueKind.Binary);
            k.SetValue("1", (byte[])[.. myComputer, .. DriveItem('X'), 0, 0], RegistryValueKind.Binary);
            k.SetValue("MRUListEx", MruList(1, 0), RegistryValueKind.Binary);
        }
        using (var k = Key(@"ComDlg32\LastVisitedPidlMRU"))
        {
            k.SetValue("0", (byte[])[.. Encoding.Unicode.GetBytes("EXCEL.EXE\0"), .. myComputer, .. DriveItem('X'), 0, 0], RegistryValueKind.Binary);
            k.SetValue("MRUListEx", MruList(0), RegistryValueKind.Binary);
        }
        var found = new DialogMruSource(HKCU, $@"{_reg}\ComDlg32").Find(_ctx).ToList();
        Assert.Equal(2, found.Count);
        TraceCleaner.Execute(found);

        using var r = HKCU.OpenSubKey($@"{_reg}\ComDlg32\OpenSavePidlMRU\xlsx")!;
        Assert.NotNull(r.GetValue("0"));
        Assert.Null(r.GetValue("1"));
        Assert.Equal([0u, 0xFFFFFFFF], ReadMru(r));
    }

    [Fact]
    public void Shellbags_RemoveDriveBranch_KeepOthers()
    {
        using (var root = Key("BagMRU"))
        {
            root.SetValue("0", (byte[])[0x14, 0x00, 0x1F, 0x50, .. new byte[16]], RegistryValueKind.Binary); // Компютър
            root.SetValue("MRUListEx", MruList(0), RegistryValueKind.Binary);
        }
        using (var pc = Key(@"BagMRU\0"))
        {
            pc.SetValue("0", DriveItem('C'), RegistryValueKind.Binary);
            pc.SetValue("1", DriveItem('X'), RegistryValueKind.Binary);
            pc.SetValue("MRUListEx", MruList(1, 0), RegistryValueKind.Binary);
        }
        Key(@"BagMRU\0\0").Dispose();
        using (var x = Key(@"BagMRU\0\1")) x.SetValue("0", (byte[])[1, 2, 3], RegistryValueKind.Binary); // папка в контейнера
        Key(@"BagMRU\0\1\0").Dispose();

        var found = new ShellbagsSource(HKCU, [$@"{_reg}\BagMRU"]).Find(_ctx).ToList();
        Assert.Single(found);
        TraceCleaner.Execute(found);

        using var r = HKCU.OpenSubKey($@"{_reg}\BagMRU\0")!;
        Assert.Contains("0", r.GetSubKeyNames());
        Assert.DoesNotContain("1", r.GetSubKeyNames());
        Assert.Null(r.GetValue("1"));
        Assert.Equal([0u, 0xFFFFFFFF], ReadMru(r));
    }

    [Fact]
    public void MountPoints_RemovesVeraCryptEntries_ExceptMountedNow()
    {
        var guid = "{11111111-2222-3333-4444-555555555555}";
        using (var md = Key("MountedDevices"))
        {
            md.SetValue(@"\DosDevices\C:", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, RegistryValueKind.Binary);
            md.SetValue(@"\DosDevices\E:", Encoding.ASCII.GetBytes("VeraCryptVolumeZ"), RegistryValueKind.Binary);
            md.SetValue($@"\??\Volume{guid}", Encoding.ASCII.GetBytes("VeraCryptVolumeX"), RegistryValueKind.Binary);
            md.SetValue(@"\??\Volume{99999999-2222-3333-4444-555555555555}", Encoding.ASCII.GetBytes("VeraCryptVolumeT"), RegistryValueKind.Binary);
        }
        Key($@"MountPoints2\{guid}").Dispose();
        Key(@"MountPoints2\{AAAAAAAA-2222-3333-4444-555555555555}").Dispose(); // чужд том

        var src = new MountPointsSource(HKCU, HKCU, $@"{_reg}\MountedDevices", $@"{_reg}\MountPoints2");
        var found = src.Find(_ctx).ToList();
        Assert.Equal(3, found.Count); // E:, Volume{guid}, MountPoints2\{guid}
        TraceCleaner.Execute(found);

        using var r = HKCU.OpenSubKey($@"{_reg}\MountedDevices")!;
        Assert.NotNull(r.GetValue(@"\DosDevices\C:"));
        Assert.Null(r.GetValue(@"\DosDevices\E:"));
        Assert.NotNull(r.GetValue(@"\??\Volume{99999999-2222-3333-4444-555555555555}")); // T е отворен сега
        using var mp = HKCU.OpenSubKey($@"{_reg}\MountPoints2")!;
        Assert.Equal(["{AAAAAAAA-2222-3333-4444-555555555555}"], mp.GetSubKeyNames());
    }

    /// <summary>Минимален .lnk с LinkInfo → LocalBasePath.</summary>
    private static byte[] FakeLnk(string target)
    {
        var path = Encoding.Default.GetBytes(target + "\0");
        var b = new byte[0x4C + 0x1C + path.Length];
        BitConverter.GetBytes(0x4C).CopyTo(b, 0);
        BitConverter.GetBytes(0x2u).CopyTo(b, 0x14);                 // HasLinkInfo
        int li = 0x4C;
        BitConverter.GetBytes(0x1C + path.Length).CopyTo(b, li);     // размер
        BitConverter.GetBytes(0x1C).CopyTo(b, li + 4);               // размер на заглавката
        BitConverter.GetBytes(0x1).CopyTo(b, li + 8);                // VolumeIDAndLocalBasePath
        BitConverter.GetBytes(0x1C).CopyTo(b, li + 0x10);            // LocalBasePathOffset
        path.CopyTo(b, li + 0x1C);
        return b;
    }

    [Fact]
    public void RecentLinks_AndRecentDocs()
    {
        var recent = Path.Combine(_dir, "Recent");
        Directory.CreateDirectory(recent);
        File.WriteAllBytes(Path.Combine(recent, "tajno.xlsx.lnk"), FakeLnk(@"X:\tajno.xlsx"));
        File.WriteAllBytes(Path.Combine(recent, "istinski.docx.lnk"), FakeLnk(@"C:\Docs\istinski.docx"));
        using (var k = Key("RecentDocs"))
        {
            k.SetValue("0", Encoding.Unicode.GetBytes("tajno.xlsx\0tajno.xlsx.lnk\0"), RegistryValueKind.Binary);
            k.SetValue("1", Encoding.Unicode.GetBytes("istinski.docx\0istinski.docx.lnk\0"), RegistryValueKind.Binary);
            k.SetValue("MRUListEx", MruList(0, 1), RegistryValueKind.Binary);
        }

        var found = new RecentLinksSource([recent], HKCU, $@"{_reg}\RecentDocs").Find(_ctx).ToList();
        Assert.Equal(2, found.Count);
        Assert.Contains(found, f => f.Detail == @"X:\tajno.xlsx");
        TraceCleaner.Execute(found);

        Assert.False(File.Exists(Path.Combine(recent, "tajno.xlsx.lnk")));
        Assert.True(File.Exists(Path.Combine(recent, "istinski.docx.lnk")));
        using var r = HKCU.OpenSubKey($@"{_reg}\RecentDocs")!;
        Assert.Null(r.GetValue("0"));
        Assert.NotNull(r.GetValue("1"));
        Assert.Equal([1u, 0xFFFFFFFF], ReadMru(r));
    }

    [Fact]
    public void Prefetch_RemovesOnlyFilesMentioningContainerVolume()
    {
        var pf = Path.Combine(_dir, "Prefetch");
        Directory.CreateDirectory(pf);
        File.WriteAllBytes(Path.Combine(pf, "EXCEL.EXE-1234.pf"),
            [.. "SCCA"u8, .. Encoding.Unicode.GetBytes(@"\DEVICE\VERACRYPTVOLUMEX\TAJNO.XLSX")]);
        File.WriteAllBytes(Path.Combine(pf, "NOTEPAD.EXE-5678.pf"),
            [.. "SCCA"u8, .. Encoding.Unicode.GetBytes(@"\VOLUME{01D}\USERS\A.TXT")]);

        var found = new PrefetchSource(pf).Find(_ctx).ToList();
        Assert.Single(found);
        TraceCleaner.Execute(found);
        Assert.False(File.Exists(Path.Combine(pf, "EXCEL.EXE-1234.pf")));
        Assert.True(File.Exists(Path.Combine(pf, "NOTEPAD.EXE-5678.pf")));
    }

    [Fact]
    public void Prefetch_MatchesVolumeSerialOfContainer()
    {
        var pf = Path.Combine(_dir, "Prefetch2");
        Directory.CreateDirectory(pf);
        File.WriteAllBytes(Path.Combine(pf, "WINWORD.EXE-1.pf"),
            [.. "SCCA"u8, .. Encoding.Unicode.GetBytes(@"\VOLUME{01dcf2ac330f6bbb-1a2b3c4d}\TAJNO.DOCX")]);
        File.WriteAllBytes(Path.Combine(pf, "WINWORD.EXE-2.pf"),
            [.. "SCCA"u8, .. Encoding.Unicode.GetBytes(@"\VOLUME{01dcf2ac330f6bbb-3833338d}\USERS\A.DOCX")]);
        var ctx = new TraceContext { Letters = new HashSet<char> { 'X' }, VolumeSerials = new HashSet<uint> { 0x1A2B3C4D } };
        var found = new PrefetchSource(pf).Find(ctx).ToList();
        Assert.Single(found);
        Assert.Equal("WINWORD.EXE-1.pf", found[0].Detail);
    }

    [Fact]
    public void ReportOnlyItems_AreNotExecuted()
    {
        bool called = false;
        var r = TraceCleaner.Execute([new TraceItem("x", "y", "z", () => called = true) { ReportOnly = true }]);
        Assert.False(called);
        Assert.Equal(0, r.Removed);
    }
}
