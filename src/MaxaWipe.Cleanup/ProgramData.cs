using System.Text.RegularExpressions;

namespace MaxaWipe.Cleanup;

/// <summary>Програмата, за която търсим данни (само каквото е нужно – Cleanup не знае за регистъра).</summary>
public sealed record ProgramRef(string Name, string Publisher, string InstallLocation = "", string PackageFamilyName = "");

/// <summary>Вид данни на програма (категория в прегледа). History/Cookies/Passwords – само от познатата база (стъпка 6).</summary>
public enum ProgramDataKind { Cache, Logs, Crash, History, Cookies, Passwords }

/// <summary>
/// MaxaWipe (стъпка 3): кеш, логове и отчети за сривове на ЕДНА програма – общо правило, без готова база
/// (базата за браузъри, Office и др. е в стъпка 6).
///
/// Как се намират папките на програмата: в AppData\Local, AppData\Roaming, AppData\LocalLow и ProgramData –
/// папка с името на програмата (или без името на издателя отпред), или папка на издателя → подпапка на
/// програмата. Папка само на издателя (напр. „Microsoft“, „Google“) НИКОГА не се взима цялата.
///
/// Какво се предлага: само подпапки, които по име са кеш/временни, логове или отчети за сривове – и от тях се
/// трие САМО СЪДЪРЖАНИЕТО (папката остава, настройките на програмата не се пипат).
/// Store приложения: само %LOCALAPPDATA%\Packages\&lt;PFN&gt;\TempState, AC\INetCache, AC\Temp.
/// </summary>
public sealed class ProgramDataScanner(IEnumerable<string>? roots = null, string? packagesRoot = null)
{
    public const string CategoryCache = "Програма – кеш и временни файлове";
    public const string CategoryLogs = "Програма – логове";
    public const string CategoryCrash = "Програма – отчети за сривове";
    public const string CategoryHistory = "Програма – история";
    public const string CategoryCookies = "Програма – бисквитки и данни на сайтове";
    public const string CategoryPasswords = "Програма – пароли и автопопълване";

    public static string CategoryOf(ProgramDataKind k) => k switch
    {
        ProgramDataKind.Cache => CategoryCache,
        ProgramDataKind.Logs => CategoryLogs,
        ProgramDataKind.History => CategoryHistory,
        ProgramDataKind.Cookies => CategoryCookies,
        ProgramDataKind.Passwords => CategoryPasswords,
        _ => CategoryCrash,
    };

    private readonly string[] _roots = (roots ?? DefaultRoots()).ToArray();
    private readonly string _packages = packagesRoot ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");

    public static IEnumerable<string> DefaultRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return local;
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        yield return Path.Combine(Path.GetDirectoryName(local)!, "LocalLow");
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    }

    // Имена на папки (точно, без значение на главни/малки букви).
    private static readonly Dictionary<string, ProgramDataKind> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Cache"] = ProgramDataKind.Cache, ["Cache2"] = ProgramDataKind.Cache, ["Caches"] = ProgramDataKind.Cache,
        ["Code Cache"] = ProgramDataKind.Cache, ["GPUCache"] = ProgramDataKind.Cache, ["ShaderCache"] = ProgramDataKind.Cache,
        ["GrShaderCache"] = ProgramDataKind.Cache, ["DawnCache"] = ProgramDataKind.Cache, ["DawnWebGPUCache"] = ProgramDataKind.Cache,
        ["DawnGraphiteCache"] = ProgramDataKind.Cache, ["CachedData"] = ProgramDataKind.Cache,
        ["Temp"] = ProgramDataKind.Cache, ["Tmp"] = ProgramDataKind.Cache,
        ["Logs"] = ProgramDataKind.Logs, ["Log"] = ProgramDataKind.Logs,
        ["Crashpad"] = ProgramDataKind.Crash, ["CrashReports"] = ProgramDataKind.Crash, ["Crash Reports"] = ProgramDataKind.Crash,
        ["CrashDumps"] = ProgramDataKind.Crash, ["Crashes"] = ProgramDataKind.Crash, ["Minidumps"] = ProgramDataKind.Crash,
    };

    /// <summary>Имената на папките за кеш/логове/сривове (ползва ги и търсачът на непознати кешове).</summary>
    internal static IReadOnlyDictionary<string, ProgramDataKind> FolderNames => Names;

    // Имена, които никога не са „папката на програмата“ – твърде общи.
    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Packages", "Programs", "Temp", "Tmp", "Common Files", "Package Cache", "Application Data",
        "Desktop", "Documents", "Microsoft Corporation", "Google", "Apple", "Intel", "NVIDIA", "AMD", "Adobe", "Mozilla",
        "Oracle", "Realtek", "Dell", "HP", "Lenovo", "Software", "Cache", "Logs", "Data", "App", "Apps", "Setup", "Update",
    };

    private const int MaxDepth = 6;

    /// <summary>Папките на програмата (кандидати), в които се търси.</summary>
    public List<string> ProgramFolders(ProgramRef p)
    {
        var names = NameVariants(p.Name, p.Publisher);
        var pubs = PublisherVariants(p.Publisher);
        var res = new List<string>();
        foreach (var root in _roots.Where(Directory.Exists))
        {
            foreach (var n in names)
            {
                Add(Path.Combine(root, n));
                foreach (var pub in pubs) Add(Path.Combine(root, pub, n));
            }
        }
        return res;

        void Add(string dir)
        {
            if (Directory.Exists(dir) && !res.Any(r => r.Equals(dir, StringComparison.OrdinalIgnoreCase) || IsUnder(dir, r)))
            {
                res.RemoveAll(r => IsUnder(r, dir));
                res.Add(dir);
            }
        }
    }

    /// <summary>Намира кеш/логове/сривове на програмата. Нищо не трие.</summary>
    public List<(TraceItem Item, ProgramDataKind Kind)> Find(ProgramRef p, TraceContext ctx, bool running = false)
    {
        var res = new List<(TraceItem, ProgramDataKind)>();
        foreach (var dir in ProgramFolders(p))
            Walk(new DirectoryInfo(dir), 0, p, ctx, running, res);

        if (p.PackageFamilyName.Length > 0)
        {
            var pkg = Path.Combine(_packages, p.PackageFamilyName);
            foreach (var sub in new[] { "TempState", @"AC\INetCache", @"AC\Temp" })
            {
                var d = Path.Combine(pkg, sub);
                if (Directory.Exists(d)) AddItem(d, ProgramDataKind.Cache, p, ctx, running, res);
            }
        }
        return res;
    }

    private void Walk(DirectoryInfo dir, int depth, ProgramRef p, TraceContext ctx, bool running, List<(TraceItem, ProgramDataKind)> res)
    {
        if (depth > MaxDepth) return;
        List<DirectoryInfo> subs;
        try { subs = dir.EnumerateDirectories().ToList(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return; }
        foreach (var s in subs)
        {
            if (s.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue; // не влизаме във връзки
            if (Names.TryGetValue(s.Name, out var kind)) AddItem(s.FullName, kind, p, ctx, running, res);
            else Walk(s, depth + 1, p, ctx, running, res);
        }
    }

    private static void AddItem(string dir, ProgramDataKind kind, ProgramRef p, TraceContext ctx, bool running,
        List<(TraceItem, ProgramDataKind)> res)
    {
        var (size, _) = FileTools.Measure(dir);
        bool empty;
        try { empty = !Directory.EnumerateFileSystemEntries(dir).Any(); } catch { empty = true; }
        if (empty) return;
        string d = dir;
        res.Add((new TraceItem(CategoryOf(kind), p.Name, dir, () => FileTools.DeleteContents(d, ctx.Secure))
        {
            Size = size,
            Recommended = !running, // докато програмата работи – без отметка
        }, kind));
    }

    // ---- Имена ----

    // „(x64)“, „ 23.01…“, „ v2…“, „ version 1.0“ (Inno Setup), „ версия 2“, „ x64…“ – махат се.
    private static readonly Regex Noise = new(@"\s*\((?:[^)]*)\)|\s+(?:version|ver\.?|версия)\s*\d.*$|\s+v?\d+(?:[.\-]\d+)*\b.*$|\s+(?:x64|x86|64-bit|32-bit)\b.*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Company = new(@",?\s*\b(?:Inc|Ltd|LLC|GmbH|Corp|Corporation|Co|S\.A|SA|AG|Limited|Software|Technologies|AB|OOD|EOOD|BV)\b\.?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>„Mozilla Firefox (x64 bg)“ → „Mozilla Firefox“, „Firefox“, „MozillaFirefox“.</summary>
    public static List<string> NameVariants(string name, string publisher)
    {
        var core = Noise.Replace(name, "").Trim();
        var list = new List<string> { core, core.Replace(" ", "") };
        foreach (var pub in PublisherVariants(publisher))
            if (core.StartsWith(pub + " ", StringComparison.OrdinalIgnoreCase))
                list.Add(core[(pub.Length + 1)..].Trim());
        return list.Where(n => n.Length >= 3 && !Stop.Contains(n) && n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>„Mozilla Corporation“ → „Mozilla“; „Google LLC“ → „Google“. Издателят е само „родител“ – не се търси сам.</summary>
    public static List<string> PublisherVariants(string publisher)
    {
        var p = Company.Replace(publisher, "").Trim().TrimEnd(',', '.').Trim();
        var list = new List<string>();
        if (p.Length >= 2) list.Add(p);
        var first = p.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (first is { Length: >= 2 }) list.Add(first);
        return list.Where(n => n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool IsUnder(string path, string folder) =>
        path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
}
