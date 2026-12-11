namespace MaxaWipe.Cleanup;

// MaxaWipe (стъпка 8): ниво 3 – търсач на НЕПОЗНАТИ кешове. Хваща кеш/логове/сривове на програми, които
// нивата 1 и 2 не познават (преносими програми, програми без запис в „Програми и компоненти“, остатъци).
// Само показва – ВСИЧКО е без отметка, решава потребителят. Трие се само СЪДЪРЖАНИЕТО на кеш папката.

/// <summary>Какво се показва за една непозната кеш папка (без пътя, той е в Location).</summary>
public sealed record UnknownCacheInfo(string Root, string Relative, DateTime Newest);

public sealed class UnknownCacheSource : ITraceSource
{
    public const string Category = "Непознати кешове";

    /// <summary>По-малките не се показват – иначе списъкът е безкраен.</summary>
    public const long DefaultMinSize = 1024 * 1024;

    private const int MaxDepth = 6;

    private readonly (string Path, string Label)[] _roots;
    private readonly Func<IEnumerable<string>> _covered;
    private readonly long _minSize;

    /// <param name="roots">Къде се търси (по подразбиране AppData\Local, Roaming, LocalLow и ProgramData).</param>
    /// <param name="covered">
    /// Папките, които нивата 1 и 2 вече покриват (папките на инсталираните програми и на познатата база) –
    /// нищо под тях не се показва. Вика се при всяко търсене.
    /// </param>
    public UnknownCacheSource(IEnumerable<(string Path, string Label)>? roots = null,
        Func<IEnumerable<string>>? covered = null, long minSize = DefaultMinSize)
    {
        _roots = (roots ?? DefaultRoots()).ToArray();
        _covered = covered ?? (() => []);
        _minSize = minSize;
    }

    public static IEnumerable<(string Path, string Label)> DefaultRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return (local, "Local");
        yield return (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Roaming");
        yield return (Path.Combine(Path.GetDirectoryName(local)!, "LocalLow"), "LocalLow");
        yield return (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProgramData");
    }

    /// <summary>
    /// Папки (относително към корена), в които не се влиза: системните на Windows, Store, временните файлове и
    /// сривовете (те са в ниво 1), самите инсталирани програми, кешът на инсталаторите (нужен за поправка/махане).
    /// </summary>
    private static readonly string[] SkipRelative =
    [
        @"Microsoft\Windows", "Packages", "Temp", "CrashDumps", "Programs", "Package Cache", "Microsoft",
        "Comms", "ConnectedDevicesPlatform", "D3DSCache", "PeerDistRepub", "regid.1991-06.com.microsoft",
        "USOShared", "USOPrivate", "SoftwareDistribution", // Windows Update
    ];

    /// <summary>Имена на папки, в които няма смисъл да се влиза (бавно и не са кеш на програма).</summary>
    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", "site-packages", "WindowsApps",
    };

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var items = new List<TraceItem>();
        if (ctx.Mode != TraceMode.All) return items;
        var covered = _covered().Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => Path.GetFullPath(c).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Покрита папка, която е цял корен (или над него), би скрила всичко – не се брои.
        var rootsFull = _roots.Select(r => Path.GetFullPath(r.Path).TrimEnd('\\')).ToList();
        covered.RemoveAll(c => rootsFull.Any(r => r.Equals(c, StringComparison.OrdinalIgnoreCase) || IsUnder(r, c)) || c.Length <= 3);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, label) in _roots)
        {
            if (!Directory.Exists(root)) continue;
            var full = Path.GetFullPath(root).TrimEnd('\\');
            if (!seen.Add(full)) continue;
            var skip = SkipRelative.Select(s => Path.Combine(full, s)).ToList();
            Walk(new DirectoryInfo(full), 0, full, label, skip, covered, ctx, items);
        }
        return items;
    }

    private void Walk(DirectoryInfo dir, int depth, string root, string label, List<string> skip, List<string> covered,
        TraceContext ctx, List<TraceItem> items)
    {
        if (depth > MaxDepth) return;
        List<DirectoryInfo> subs;
        try { subs = dir.EnumerateDirectories().ToList(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return; }
        foreach (var s in subs)
        {
            if (s.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue; // не влизаме във връзки
            var path = s.FullName.TrimEnd('\\');
            if (SkipNames.Contains(s.Name)) continue;
            if (skip.Any(k => path.Equals(k, StringComparison.OrdinalIgnoreCase))) continue;
            if (covered.Any(c => path.Equals(c, StringComparison.OrdinalIgnoreCase) || IsUnder(path, c))) continue;

            // Самата папка на програмата не е кеш, дори да се казва „Temp“/„Cache“ (на първо ниво под корена).
            if (depth > 0 && ProgramDataScanner.FolderNames.ContainsKey(s.Name))
            {
                Add(s, root, label, ctx, items);
                continue; // в кеш папката не се търси по-навътре
            }
            Walk(s, depth + 1, root, label, skip, covered, ctx, items);
        }
    }

    private void Add(DirectoryInfo dir, string root, string label, TraceContext ctx, List<TraceItem> items)
    {
        var (size, newest) = FileTools.Measure(dir.FullName);
        if (size < _minSize) return;
        var rel = dir.FullName.Substring(root.Length).TrimStart('\\');
        string d = dir.FullName;
        items.Add(new TraceItem(Category, d, rel, () => FileTools.DeleteContents(d, ctx.Secure))
        {
            Size = size,
            Recommended = false, // непознато – решава потребителят
            Tag = new UnknownCacheInfo(label, rel, newest),
        });
    }

    private static bool IsUnder(string path, string folder) =>
        path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Папките, които познатата база покрива (корените на браузърите и папките на записите ѝ).</summary>
    public static IEnumerable<string> KnownCovered(Known.KnownDb db)
    {
        foreach (var k in db.Programs)
        {
            foreach (var r in k.Roots.Append(k.LocalRoot ?? ""))
                if (r.Length > 0)
                    foreach (var p in Known.KnownFinder.Expand(r)) yield return p;
            foreach (var it in k.Items.Where(i => i.Type is "files" or "dir-contents" or "ini-section" or "xml-children"))
                foreach (var p in Known.KnownFinder.Expand(it.Path))
                    yield return Directory.Exists(p) ? p : Path.GetDirectoryName(p) ?? p;
        }
    }
}
