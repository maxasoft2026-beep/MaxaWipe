using MaxaWipe.Cleanup;
using Xunit.Abstractions;

namespace MaxaWipe.Tests;

/// <summary>
/// САМО ТЪРСЕНЕ на истинския компютър (Plan) – нищо не се трие. Пуска се ръчно:
/// dotnet test --filter Category=DryRun (с админ права, за да види Prefetch и HKLM).
/// </summary>
[Trait("Category", "DryRun")]
public class TraceDryRunTests(ITestOutputHelper log)
{
    /// <summary>Режим „контейнери“: буквите, които VeraCrypt някога е ползвал, без заетите сега от дискове/мрежа.</summary>
    [Fact]
    public void ListContainerTraces_ReadOnly()
    {
        var busy = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var letters = MountPointsSource.LettersEverUsed().Where(l => !busy.Contains(l) && l > 'C').ToHashSet();
        log.WriteLine("Букви на VeraCrypt (без заетите сега): " + string.Join(",", letters.OrderBy(c => c)));
        Show(TraceCleaner.ForWindows().Plan(new TraceContext { Letters = letters }));
    }

    /// <summary>Режим „всичко“ – колко следи има по видове (само брой, без пътищата).</summary>
    [Fact]
    public void ListAllTraces_CountsOnly_ReadOnly()
    {
        var items = TraceCleaner.ForGeneralCleanup().Plan(TraceContext.ForAll());
        foreach (var g in items.GroupBy(i => i.Category).OrderBy(g => g.Key))
            log.WriteLine($"{g.Key}: {g.Count()} (сигурни {g.Count(i => i.Recommended)}, без отметка {g.Count(i => !i.Recommended)}), " +
                          $"{g.Sum(i => i.Size) / 1048576.0:0.0} МБ (отметнати {g.Where(i => i.Recommended).Sum(i => i.Size) / 1048576.0:0.0} МБ)");
        foreach (var i in items.Where(i => i.Size > 100L << 20).OrderByDescending(i => i.Size))
            log.WriteLine($"  голямо: {i.Category} | {i.Detail} | {i.Size / 1048576.0:0} МБ | {(i.Recommended ? "с отметка" : "без отметка")}");
        log.WriteLine($"ОБЩО: {items.Count}");
        Assert.All(items, i => Assert.False(string.IsNullOrEmpty(i.Category)));
    }

    private void Show(IReadOnlyList<TraceItem> items)
    {
        foreach (var i in items)
            log.WriteLine($"{(i.ReportOnly ? "[само за сведение] " : "")}{(i.Recommended ? "" : "[без отметка] ")}{i.Category} | {i.Detail} | {i.Location}");
        log.WriteLine($"ОБЩО: {items.Count}");
    }

    /// <summary>Само четене: как Prefetch записва пътищата към файлове от тестовите контейнери.</summary>
    [Fact]
    public void ShowHowPrefetchNamesContainerFiles_ReadOnly()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
        string[] files;
        try { files = Directory.GetFiles(dir, "*.pf"); }
        catch (UnauthorizedAccessException) { log.WriteLine("Без админ права – Prefetch не се чете."); return; }
        var needles = new[] { "FALSHIV", "OTVOREN", "PREDI.TXT", "VERACRYPT" };
        int shown = 0;
        foreach (var f in files)
        {
            byte[] d;
            try { d = Prefetch.ReadDecompressed(f); } catch { continue; }
            var text = System.Text.Encoding.Unicode.GetString(d);
            foreach (var n in needles)
            {
                int i = text.IndexOf(n, StringComparison.OrdinalIgnoreCase);
                if (i < 0) continue;
                int s = text.LastIndexOf('\0', i) + 1;
                int e = text.IndexOf('\0', i);
                log.WriteLine($"{Path.GetFileName(f)}: {text[s..(e < 0 ? Math.Min(text.Length, i + 100) : e)]}");
                if (++shown > 30) return;
                break;
            }
        }
        log.WriteLine($"Прегледани .pf: {files.Length}, намерени: {shown}");
    }
}
