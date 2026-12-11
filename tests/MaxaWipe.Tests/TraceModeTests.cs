using System.Text;
using MaxaWipe.Cleanup;
using Microsoft.Win32;

namespace MaxaWipe.Tests;

/// <summary>
/// Режимите на MaxaWipe („всичко“, „по буква“, „по папка“) и поправката за две следи в един ключ.
/// САМО с пробен регистър (HKCU\Software\MaxaWipeTest_…) и пробни папки.
/// </summary>
public class TraceModeTests : IDisposable
{
    private readonly string _reg = @"Software\MaxaWipeTest_" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _dir;
    private static readonly RegistryKey HKCU = Registry.CurrentUser;

    public TraceModeTests()
    {
        _dir = Path.Combine(SkeletonTests.FindRepoRoot(), "test-sandbox", "mode_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        HKCU.DeleteSubKeyTree(_reg, false);
        Directory.Delete(_dir, true);
    }

    private RegistryKey Key(string sub) => HKCU.CreateSubKey($@"{_reg}\{sub}")!;
    private static byte[] MruList(params uint[] idx) => idx.Append(0xFFFFFFFF).SelectMany(BitConverter.GetBytes).ToArray();
    private static byte[] DriveItem(char l) => [0x19, 0x00, 0x2F, (byte)l, (byte)':', (byte)'\\', .. new byte[19]];
    /// <summary>Опростен shell item на папка: [размер][0x31] … името в UTF-16 с нула.</summary>
    private static byte[] FolderItem(string name) => [0x40, 0x00, 0x31, 0, .. new byte[10], .. Encoding.Unicode.GetBytes(name + "\0"), 0, 0];
    private const string Mru = "[F00000000][T01D][O00000000]*";

    private void OfficeItems(params string[] paths)
    {
        using var k = Key(@"Office\16.0\Word\File MRU");
        for (int i = 0; i < paths.Length; i++)
        {
            k.SetValue($"Item {i + 1}", Mru + paths[i]);
            k.SetValue($"Item Metadata {i + 1}", $"<Metadata {i + 1}/>");
        }
    }

    private string[] OfficeLeft()
    {
        using var r = HKCU.OpenSubKey($@"{_reg}\Office\16.0\Word\File MRU")!;
        return Enumerable.Range(1, 20).Select(i => r.GetValue($"Item {i}") as string).TakeWhile(v => v != null)
            .Select(v => OfficeMruSource.ExtractPath(v)!).ToArray();
    }

    // ---- Поправката: две и повече следи в един ключ ----

    [Fact]
    public void OfficeMru_TwoTracesInOneKey_RemovesBoth_KeepsOthers()
    {
        OfficeItems(@"X:\a.docx", @"X:\b.docx", @"C:\Docs\moe.docx", @"X:\c.docx", @"D:\drugo.docx");
        var ctx = new TraceContext { Letters = new HashSet<char> { 'X' } };
        var found = new OfficeMruSource(HKCU, $@"{_reg}\Office").Find(ctx).ToList();
        Assert.Equal(3, found.Count);
        var r = TraceCleaner.Execute(found);
        Assert.Equal(3, r.Removed);
        // Преди поправката тук оставаше X:\c.docx, а D:\drugo.docx изчезваше.
        Assert.Equal([@"C:\Docs\moe.docx", @"D:\drugo.docx"], OfficeLeft());
        using var k = HKCU.OpenSubKey($@"{_reg}\Office\16.0\Word\File MRU")!;
        Assert.Equal("<Metadata 3/>", k.GetValue("Item Metadata 1")); // метаданните вървят със записа
        Assert.Equal("<Metadata 5/>", k.GetValue("Item Metadata 2"));
    }

    [Fact]
    public void TypedPaths_TwoTraces_RemovesBoth_KeepsOthers()
    {
        using (var k = Key(@"Explorer\TypedPaths"))
        {
            k.SetValue("url1", @"X:\a"); k.SetValue("url2", @"X:\b"); k.SetValue("url3", @"C:\Windows"); k.SetValue("url4", @"D:\");
        }
        var found = new ExplorerMruSource(HKCU, $@"{_reg}\Explorer").Find(new TraceContext { Letters = new HashSet<char> { 'X' } }).ToList();
        Assert.Equal(2, found.Count);
        TraceCleaner.Execute(found);
        using var r = HKCU.OpenSubKey($@"{_reg}\Explorer\TypedPaths")!;
        Assert.Equal(@"C:\Windows", r.GetValue("url1"));
        Assert.Equal(@"D:\", r.GetValue("url2"));
        Assert.Null(r.GetValue("url3"));
    }

    // ---- Режим „всичко“ ----

    [Fact]
    public void All_OfficeAndTypedPaths_RemovesEverything()
    {
        OfficeItems(@"C:\a.docx", @"D:\b.docx", @"\\NAS\c.docx");
        using (var k = Key(@"Explorer\TypedPaths")) { k.SetValue("url1", @"C:\Windows"); k.SetValue("url2", @"\\nas\share"); }
        var all = TraceContext.ForAll();
        var found = new OfficeMruSource(HKCU, $@"{_reg}\Office").Find(all)
            .Concat(new ExplorerMruSource(HKCU, $@"{_reg}\Explorer").Find(all)).ToList();
        Assert.Equal(5, found.Count);
        Assert.All(found, f => Assert.True(f.Recommended));
        TraceCleaner.Execute(found);
        Assert.Empty(OfficeLeft());
        using var r = HKCU.OpenSubKey($@"{_reg}\Explorer\TypedPaths")!;
        Assert.Empty(r.GetValueNames());
    }

    [Fact]
    public void All_RecentLinks_AndAllRecentDocs()
    {
        var recent = Path.Combine(_dir, "Recent");
        Directory.CreateDirectory(recent);
        File.WriteAllBytes(Path.Combine(recent, "a.lnk"), FakeLnk(@"C:\Docs\a.docx"));
        File.WriteAllBytes(Path.Combine(recent, "b.lnk"), [1, 2, 3]); // повреден
        File.WriteAllText(Path.Combine(recent, "desktop.ini"), "[.ShellClassInfo]");
        using (var k = Key("RecentDocs"))
        {
            k.SetValue("0", Encoding.Unicode.GetBytes("a.docx\0a.lnk\0"), RegistryValueKind.Binary);
            k.SetValue("1", Encoding.Unicode.GetBytes("snimka.jpg\0snimka.lnk\0"), RegistryValueKind.Binary); // .lnk вече го няма
            k.SetValue("MRUListEx", MruList(1, 0), RegistryValueKind.Binary);
        }
        var found = new RecentLinksSource([recent], HKCU, $@"{_reg}\RecentDocs").Find(TraceContext.ForAll()).ToList();
        Assert.Equal(4, found.Count);
        TraceCleaner.Execute(found);
        Assert.Equal(["desktop.ini"], Directory.GetFiles(recent).Select(Path.GetFileName));
        using var r = HKCU.OpenSubKey($@"{_reg}\RecentDocs")!;
        Assert.Null(r.GetValue("0"));
        Assert.Null(r.GetValue("1"));
    }

    [Fact]
    public void All_PrefetchAndJumpListFiles_AreUnchecked()
    {
        var pf = Path.Combine(_dir, "Prefetch");
        Directory.CreateDirectory(pf);
        File.WriteAllBytes(Path.Combine(pf, "A.EXE-1.pf"), "SCCA"u8.ToArray());
        var jl = Path.Combine(_dir, "AutomaticDestinations");
        Directory.CreateDirectory(jl);
        File.WriteAllBytes(Path.Combine(jl, "abc.automaticDestinations-ms"), [1, 2]);

        var found = new PrefetchSource(pf).Find(TraceContext.ForAll())
            .Concat(new JumpListSource([], jl).Find(TraceContext.ForAll())).ToList();
        Assert.Equal(2, found.Count);
        Assert.All(found, f => { Assert.False(f.Recommended); Assert.False(f.ReportOnly); });
        TraceCleaner.Execute(found);
        Assert.Empty(Directory.GetFiles(pf));
        Assert.Empty(Directory.GetFiles(jl));
    }

    // ---- Режим „по буква“ ----

    [Fact]
    public void Drives_OnlySelectedLetters_AndNoMountManager()
    {
        OfficeItems(@"E:\fleshka.docx", @"C:\moe.docx", @"e:\malki.docx");
        var ctx = TraceContext.ForDrives(['e']);
        var found = new OfficeMruSource(HKCU, $@"{_reg}\Office").Find(ctx).ToList();
        Assert.Equal(2, found.Count);

        using (var md = Key("MountedDevices")) md.SetValue(@"\DosDevices\E:", Encoding.ASCII.GetBytes("VeraCryptVolumeE"), RegistryValueKind.Binary);
        Assert.Empty(new MountPointsSource(HKCU, HKCU, $@"{_reg}\MountedDevices", $@"{_reg}\MountPoints2").Find(ctx));
    }

    // ---- Режим „по папка“ ----

    [Fact]
    public void Folders_PathUnderFolder_NotSiblingWithSamePrefix()
    {
        var ctx = TraceContext.ForFolders([@"d:/Лични/"]);
        Assert.Equal(@"D:\Лични", ctx.Folders[0]);
        Assert.True(ctx.MatchesPath(@"D:\Лични"));
        Assert.True(ctx.MatchesPath(@"D:\ЛИЧНИ\2025\снимка.jpg"));
        Assert.False(ctx.MatchesPath(@"D:\Лични2\a.txt"));
        Assert.False(ctx.MatchesPath(@"C:\Лични\a.txt"));
        Assert.True(TraceContext.ForFolders([@"E:\"]).MatchesPath(@"E:\nещо.txt"));
    }

    [Fact]
    public void Folders_OfficeMru()
    {
        OfficeItems(@"D:\Лични\a.docx", @"D:\Лични2\b.docx", @"D:\Работа\c.docx");
        var found = new OfficeMruSource(HKCU, $@"{_reg}\Office").Find(TraceContext.ForFolders([@"D:\Лични"])).ToList();
        Assert.Single(found);
        TraceCleaner.Execute(found);
        Assert.Equal([@"D:\Лични2\b.docx", @"D:\Работа\c.docx"], OfficeLeft());
    }

    [Fact]
    public void Folders_Dialogs_FullPathIsSure_NamesOnlyAreUnchecked()
    {
        byte[] pc = [0x14, 0x00, 0x1F, 0x50, .. new byte[16]];
        using (var k = Key(@"ComDlg32\OpenSavePidlMRU\docx"))
        {
            k.SetValue("0", (byte[])[.. pc, .. DriveItem('D'), .. FolderItem("Лични"), .. FolderItem("a.docx"), 0, 0], RegistryValueKind.Binary);
            k.SetValue("1", (byte[])[.. pc, .. DriveItem('D'), .. FolderItem("Работа"), 0, 0], RegistryValueKind.Binary);
            k.SetValue("MRUListEx", MruList(0, 1), RegistryValueKind.Binary);
        }
        using (var k = Key(@"ComDlg32\LastVisitedPidlMRU"))
        {
            k.SetValue("0", Encoding.Unicode.GetBytes("WINWORD.EXE\0D:\\Лични\\Писма\0"), RegistryValueKind.Binary);
            k.SetValue("MRUListEx", MruList(0), RegistryValueKind.Binary);
        }
        var found = new DialogMruSource(HKCU, $@"{_reg}\ComDlg32").Find(TraceContext.ForFolders([@"D:\Лични"])).ToList();
        Assert.Equal(2, found.Count);
        Assert.Single(found, f => f.Recommended && f.Location.EndsWith("LastVisitedPidlMRU")); // пълен път
        Assert.Single(found, f => !f.Recommended && f.Location.EndsWith(@"OpenSavePidlMRU\docx")); // само имена
    }

    [Fact]
    public void Folders_Shellbags_RemovesOnlyTheFolderBranch()
    {
        using (var root = Key("BagMRU")) root.SetValue("0", (byte[])[0x14, 0x00, 0x1F, 0x50, .. new byte[16]], RegistryValueKind.Binary);
        using (var pcKey = Key(@"BagMRU\0")) pcKey.SetValue("0", DriveItem('D'), RegistryValueKind.Binary);
        using (var d = Key(@"BagMRU\0\0"))
        {
            d.SetValue("0", FolderItem("Работа"), RegistryValueKind.Binary);
            d.SetValue("1", FolderItem("Лични"), RegistryValueKind.Binary);
            d.SetValue("2", FolderItem("Лични2"), RegistryValueKind.Binary);
            d.SetValue("MRUListEx", MruList(1, 0, 2), RegistryValueKind.Binary);
        }
        Key(@"BagMRU\0\0\0").Dispose();
        using (var l = Key(@"BagMRU\0\0\1")) l.SetValue("0", FolderItem("Писма"), RegistryValueKind.Binary);
        Key(@"BagMRU\0\0\1\0").Dispose();
        Key(@"BagMRU\0\0\2").Dispose();

        var found = new ShellbagsSource(HKCU, [$@"{_reg}\BagMRU"]).Find(TraceContext.ForFolders([@"D:\Лични"])).ToList();
        var one = Assert.Single(found);
        Assert.False(one.Recommended);
        TraceCleaner.Execute(found);

        using var r = HKCU.OpenSubKey($@"{_reg}\BagMRU\0\0")!;
        Assert.Equal(["0", "2"], r.GetSubKeyNames().OrderBy(s => s));
        Assert.Null(r.GetValue("1"));
        Assert.NotNull(r.GetValue("2"));
    }

    [Fact]
    public void Folders_Prefetch_DriveNotConnected_IsUnchecked()
    {
        var pf = Path.Combine(_dir, "Prefetch");
        Directory.CreateDirectory(pf);
        File.WriteAllBytes(Path.Combine(pf, "WINWORD.EXE-1.pf"),
            [.. "SCCA"u8, .. Encoding.Unicode.GetBytes(@"\VOLUME{01dcf2ac330f6bbb-1a2b3c4d}\ЛИЧНИ\ПИСМО.DOCX")]);
        File.WriteAllBytes(Path.Combine(pf, "WINWORD.EXE-2.pf"),
            [.. "SCCA"u8, .. Encoding.Unicode.GetBytes(@"\VOLUME{01dcf2ac330f6bbb-1a2b3c4d}\ЛИЧНИ2\ДРУГО.DOCX")]);
        // Буква, която няма на този компютър → няма сериен номер → приблизително.
        char missing = Enumerable.Range('M', 14).Select(c => (char)c)
            .First(c => !DriveInfo.GetDrives().Any(d => char.ToUpperInvariant(d.Name[0]) == c));
        var found = new PrefetchSource(pf).Find(TraceContext.ForFolders([$@"{missing}:\Лични"])).ToList();
        var one = Assert.Single(found);
        Assert.Equal("WINWORD.EXE-1.pf", one.Detail);
        Assert.False(one.Recommended);
    }

    // ---- Режим „контейнери“ – непроменен ----

    [Fact]
    public void Containers_IsDefault_AndSameAsMaxaVault()
    {
        var ctx = new TraceContext { Letters = new HashSet<char> { 'X' } };
        Assert.Equal(TraceMode.Containers, ctx.Mode);
        Assert.True(ctx.IsContainerPath(@"x:\a.txt"));
        Assert.False(ctx.IsContainerPath(@"C:\a.txt"));
        Assert.False(ctx.DriveMatchIsApproximate);
    }

    /// <summary>Минимален .lnk с LinkInfo → LocalBasePath.</summary>
    private static byte[] FakeLnk(string target)
    {
        var path = Encoding.Default.GetBytes(target + "\0");
        var b = new byte[0x4C + 0x1C + path.Length];
        BitConverter.GetBytes(0x4C).CopyTo(b, 0);
        BitConverter.GetBytes(0x2u).CopyTo(b, 0x14);
        int li = 0x4C;
        BitConverter.GetBytes(0x1C + path.Length).CopyTo(b, li);
        BitConverter.GetBytes(0x1C).CopyTo(b, li + 4);
        BitConverter.GetBytes(0x1).CopyTo(b, li + 8);
        BitConverter.GetBytes(0x1C).CopyTo(b, li + 0x10);
        path.CopyTo(b, li + 0x1C);
        return b;
    }
}
