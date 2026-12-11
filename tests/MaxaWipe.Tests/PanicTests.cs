using MaxaWipe.Cleanup;

namespace MaxaWipe.Tests;

/// <summary>
/// Временни копия на Office и кошчето – само с пробни папки и пробно „кошче“ (истинското кошче не се пипа).
/// От PanicTests на MaxaVault са взети само тестовете за общия код; паниката с контейнери е само там.
/// </summary>
public class PanicTests : IDisposable
{
    private readonly string _root = Path.Combine(SkeletonTests.FindRepoRoot(), "test-sandbox", "panic_" + Guid.NewGuid().ToString("N")[..6]);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private string NewDir(string name)
    {
        var d = Path.Combine(_root, name + "_" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void OfficeTemp_OnlyCopiesOfContainerFiles()
    {
        var excel = NewDir("Excel");
        var word = NewDir("Word");
        Directory.CreateDirectory(Path.Combine(excel, "falshiv-otchet((Autorecovered-13377))"));
        File.WriteAllText(Path.Combine(excel, "falshiv-otchet((Autorecovered-13377))", "x.xlsb"), "копие");
        Directory.CreateDirectory(Path.Combine(excel, "XLSTART"));
        File.WriteAllText(Path.Combine(word, "AutoRecovery save of falshiv-pismo.asd"), "копие");
        File.WriteAllText(Path.Combine(word, "AutoRecovery save of moe-drugo.asd"), "чуждо");

        var names = new[] { "falshiv-otchet.xlsx", "falshiv-pismo.docx" };
        Assert.Equal(2, OfficeTempCleaner.Find(names, [excel, word]).Count);
        Assert.Equal(2, OfficeTempCleaner.Clean(names, secure: true, [excel, word]));
        Assert.True(Directory.Exists(Path.Combine(excel, "XLSTART")));
        Assert.True(File.Exists(Path.Combine(word, "AutoRecovery save of moe-drugo.asd")));
        Assert.False(File.Exists(Path.Combine(word, "AutoRecovery save of falshiv-pismo.asd")));
    }

    [Fact]
    public void RecycleBinWipe_FakeBin_OverwritesContentOnly()
    {
        var bin = NewDir("FakeRecycleBin");
        File.WriteAllText(Path.Combine(bin, "$RABC123.txt"), "изтрит фалшив файл");
        File.WriteAllText(Path.Combine(bin, "$IABC123.txt"), "описание");
        Directory.CreateDirectory(Path.Combine(bin, "$RDEF456"));
        File.WriteAllText(Path.Combine(bin, "$RDEF456", "a.txt"), "в папка");

        File.WriteAllText(Path.Combine(bin, "desktop.ini"), "[.ShellClassInfo]");
        Assert.Equal(2, RecycleBin.Wipe([bin]));
        Assert.False(File.Exists(Path.Combine(bin, "$RABC123.txt")));
        Assert.False(Directory.Exists(Path.Combine(bin, "$RDEF456")));
        // Описанието (име, път, дата) също се маха – иначе остава следа (открито при теста на живо).
        Assert.False(File.Exists(Path.Combine(bin, "$IABC123.txt")));
        Assert.True(File.Exists(Path.Combine(bin, "desktop.ini")));
    }
}
