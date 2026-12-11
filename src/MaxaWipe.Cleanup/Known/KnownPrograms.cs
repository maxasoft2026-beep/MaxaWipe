using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;

namespace MaxaWipe.Cleanup.Known;

/// <summary>Познатата база (Known\known-programs.json).</summary>
public sealed class KnownDb
{
    public List<KnownProgram> Programs { get; set; } = [];

    private static readonly JsonSerializerOptions Opts = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip };

    public static KnownDb Parse(string json) => JsonSerializer.Deserialize<KnownDb>(json, Opts) ?? new();

    /// <summary>Базата, вградена в DLL-а.</summary>
    public static KnownDb Load()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MaxaWipe.Cleanup.known-programs.json")
                      ?? throw new InvalidOperationException("Липсва known-programs.json");
        using var r = new StreamReader(s, Encoding.UTF8);
        return Parse(r.ReadToEnd());
    }
}

public sealed class KnownProgram
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Match { get; set; } = [];
    public List<string> Exclude { get; set; } = [];
    /// <summary>„chromium“ / „firefox“ – обработват се от кода; иначе – само Items.</summary>
    public string? Kind { get; set; }
    public List<string> Roots { get; set; } = [];
    public string? LocalRoot { get; set; }
    public List<string> Processes { get; set; } = [];
    public List<KnownItem> Items { get; set; } = [];
    /// <summary>Вградена в Windows (Paint, WordPad) – няма я в списъка с програми; влиза в общото почистване.</summary>
    public bool Windows { get; set; }
    public string? Note { get; set; }

    public bool Matches(string programName) =>
        Match.Any(m => programName.Contains(m, StringComparison.OrdinalIgnoreCase)) &&
        !Exclude.Any(x => programName.Contains(x, StringComparison.OrdinalIgnoreCase));
}

public sealed class KnownItem
{
    public string Category { get; set; } = "";
    /// <summary>files | dir-contents | regkey | regvalues | ini-section | xml-children</summary>
    public string Type { get; set; } = "";
    public string Path { get; set; } = "";
    public List<string> Names { get; set; } = [];
    public string? Section { get; set; }
    public string? XPath { get; set; }
    public bool Recommended { get; set; } = true;
    public string? Note { get; set; }
}

/// <summary>
/// MaxaWipe (стъпка 6): изпълнява познатата база – намира историята, бисквитките, паролите, кеша на позната
/// програма. Нищо не трие. Отметките (bookmarks) никога не се пипат: в Chromium са отделен файл, а в Firefox
/// историята се маха с SQL в places.sqlite, без отметките.
/// </summary>
public sealed class KnownFinder(KnownDb db, RegistryKey? currentUser = null, string cuPrefix = "", Func<string, bool>? isRunning = null)
{
    public const string CategoryBrowserCache = "Браузъри – кеш";
    public const string CategoryWindowsApps = "Програми на Windows – последни файлове";

    private readonly KnownDb _db = db;
    private readonly RegistryKey _cu = currentUser ?? RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
    private readonly Func<string, bool> _isRunning = isRunning ?? (p => System.Diagnostics.Process.GetProcessesByName(p).Length > 0);

    public KnownDb Db => _db;

    /// <summary>Записите в базата за тази програма (по името).</summary>
    public List<KnownProgram> For(string programName) => _db.Programs.Where(k => !k.Windows && k.Matches(programName)).ToList();

    public bool IsKnown(string programName) => For(programName).Count > 0;

    /// <summary>Работи ли някой от процесите на познатата програма.</summary>
    public bool Running(KnownProgram k) => k.Processes.Any(_isRunning);

    /// <summary>Всичко от базата за тази програма (по категории).</summary>
    public List<(TraceItem Item, ProgramDataKind Kind)> Find(string programName, TraceContext ctx, bool running = false)
    {
        var res = new List<(TraceItem, ProgramDataKind)>();
        foreach (var k in For(programName))
            res.AddRange(FindFor(k, ctx, running || Running(k), programName));
        // Една и съща папка/файл – веднъж.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return res.Where(x => seen.Add(x.Item1.Detail)).ToList();
    }

    public List<(TraceItem Item, ProgramDataKind Kind)> FindFor(KnownProgram k, TraceContext ctx, bool running, string label)
    {
        var res = new List<(TraceItem, ProgramDataKind)>();
        switch (k.Kind)
        {
            case "chromium": Chromium(k, ctx, label, res); break;
            case "firefox": Firefox(k, ctx, label, res); break;
        }
        foreach (var it in k.Items) Generic(it, ctx, label, res);
        if (running)
            return res.Select(x => (WithRecommended(x.Item1, false), x.Item2)).ToList();
        return res;
    }

    private static TraceItem WithRecommended(TraceItem t, bool r) =>
        new(t.Category, t.Location, t.Detail, t.Remove) { Recommended = r && t.Recommended, Size = t.Size, ReportOnly = t.ReportOnly };

    private static ProgramDataKind KindOf(string c) => c switch
    {
        "history" => ProgramDataKind.History,
        "cookies" => ProgramDataKind.Cookies,
        "passwords" => ProgramDataKind.Passwords,
        "logs" => ProgramDataKind.Logs,
        _ => ProgramDataKind.Cache,
    };

    // ---- Пътища ----

    /// <summary>%ПРОМЕНЛИВИ% + „*“ в папките → съществуващите пътища.</summary>
    public static List<string> Expand(string path)
    {
        var p = Environment.ExpandEnvironmentVariables(path);
        if (!p.Contains('*')) return File.Exists(p) || Directory.Exists(p) ? [p] : [];
        var parts = p.Split('\\');
        var cur = new List<string> { parts[0] + "\\" };
        foreach (var part in parts.Skip(1))
        {
            var next = new List<string>();
            foreach (var c in cur)
            {
                if (!Directory.Exists(c)) continue;
                if (part.Contains('*'))
                {
                    try { next.AddRange(Directory.GetFileSystemEntries(c, part)); } catch { }
                }
                else next.Add(Path.Combine(c, part));
            }
            cur = next;
        }
        return cur.Where(x => File.Exists(x) || Directory.Exists(x)).ToList();
    }

    private static void AddFile(string file, ProgramDataKind kind, string label, List<(TraceItem, ProgramDataKind)> res, bool recommended = true)
    {
        if (!File.Exists(file)) return;
        string f = file;
        res.Add((new TraceItem(ProgramDataScanner.CategoryOf(kind), label, f, () => File.Delete(f))
            { Size = FileTools.Measure(f).Size, Recommended = recommended }, kind));
    }

    private static void AddDirContents(string dir, ProgramDataKind kind, string label, TraceContext ctx, List<(TraceItem, ProgramDataKind)> res, bool recommended = true)
    {
        if (!Directory.Exists(dir)) return;
        bool empty;
        try { empty = !Directory.EnumerateFileSystemEntries(dir).Any(); } catch { empty = true; }
        if (empty) return;
        string d = dir;
        res.Add((new TraceItem(ProgramDataScanner.CategoryOf(kind), label, d, () => FileTools.DeleteContents(d, ctx.Secure))
            { Size = FileTools.Measure(d).Size, Recommended = recommended }, kind));
    }

    // ---- Chromium (Chrome, Edge, Brave, Opera, Vivaldi): всички профили ----

    private static readonly string[] ChrCache = ["Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage", @"Service Worker\ScriptCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache"];
    private static readonly string[] ChrHistory = ["History", "History-journal", "Visited Links", "Top Sites", "Top Sites-journal", "Shortcuts", "Shortcuts-journal",
        "Network Action Predictor", "Network Action Predictor-journal", "Current Session", "Current Tabs", "Last Session", "Last Tabs"];
    private static readonly string[] ChrCookies = ["Cookies", "Cookies-journal", @"Network\Cookies", @"Network\Cookies-journal"];
    private static readonly string[] ChrCookieDirs = ["Local Storage", "Session Storage", "IndexedDB"];
    private static readonly string[] ChrPasswords = ["Login Data", "Login Data-journal", "Login Data For Account", "Login Data For Account-journal", "Web Data", "Web Data-journal"];

    /// <summary>Профилите: „Default“, „Profile N“ или самата папка (Opera).</summary>
    public static List<string> ChromiumProfiles(string root)
    {
        if (!Directory.Exists(root)) return [];
        var res = new List<string>();
        if (File.Exists(Path.Combine(root, "Preferences")) || File.Exists(Path.Combine(root, "History"))) res.Add(root);
        foreach (var d in Directory.EnumerateDirectories(root))
        {
            var n = Path.GetFileName(d);
            if (n == "Default" || n.StartsWith("Profile ", StringComparison.Ordinal)) res.Add(d);
        }
        return res;
    }

    private void Chromium(KnownProgram k, TraceContext ctx, string label, List<(TraceItem, ProgramDataKind)> res)
    {
        foreach (var root in k.Roots.SelectMany(Expand).Where(Directory.Exists))
            foreach (var prof in ChromiumProfiles(root))
            {
                foreach (var c in ChrCache) AddDirContents(Path.Combine(prof, c), ProgramDataKind.Cache, label, ctx, res);
                foreach (var h in ChrHistory) AddFile(Path.Combine(prof, h), ProgramDataKind.History, label, res);
                AddDirContents(Path.Combine(prof, "Sessions"), ProgramDataKind.History, label, ctx, res);
                foreach (var c in ChrCookies) AddFile(Path.Combine(prof, c), ProgramDataKind.Cookies, label, res);
                foreach (var c in ChrCookieDirs) AddDirContents(Path.Combine(prof, c), ProgramDataKind.Cookies, label, ctx, res);
                foreach (var pw in ChrPasswords) AddFile(Path.Combine(prof, pw), ProgramDataKind.Passwords, label, res);
                // „Bookmarks“ (отметките) – НЕ се пипа.
            }
    }

    // ---- Firefox: всички профили от profiles.ini ----

    /// <summary>(roaming профил, local профил) от profiles.ini.</summary>
    public static List<(string Roaming, string? Local)> FirefoxProfiles(string root, string? localRoot)
    {
        var ini = Path.Combine(root, "profiles.ini");
        var res = new List<(string, string?)>();
        if (!File.Exists(ini)) return res;
        string? path = null; bool relative = true;
        void Flush()
        {
            if (path == null) return;
            var rel = path.Replace('/', '\\');
            var roaming = relative ? Path.Combine(root, rel) : rel;
            var local = relative && localRoot != null ? Path.Combine(localRoot, rel) : null;
            if (Directory.Exists(roaming)) res.Add((roaming, local));
            path = null; relative = true;
        }
        foreach (var line in File.ReadAllLines(ini))
        {
            var l = line.Trim();
            if (l.StartsWith('[')) { Flush(); continue; }
            if (l.StartsWith("Path=", StringComparison.OrdinalIgnoreCase)) path = l[5..];
            else if (l.StartsWith("IsRelative=", StringComparison.OrdinalIgnoreCase)) relative = l[11..] != "0";
        }
        Flush();
        return res.DistinctBy(r => r.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void Firefox(KnownProgram k, TraceContext ctx, string label, List<(TraceItem, ProgramDataKind)> res)
    {
        var local = k.LocalRoot != null ? Environment.ExpandEnvironmentVariables(k.LocalRoot) : null;
        foreach (var root in k.Roots.SelectMany(Expand).Where(Directory.Exists))
            foreach (var (prof, localProf) in FirefoxProfiles(root, local))
            {
                if (localProf != null)
                {
                    AddDirContents(Path.Combine(localProf, "cache2"), ProgramDataKind.Cache, label, ctx, res);
                    AddDirContents(Path.Combine(localProf, "startupCache"), ProgramDataKind.Cache, label, ctx, res);
                }
                var places = Path.Combine(prof, "places.sqlite");
                if (File.Exists(places))
                {
                    long visits = 0;
                    try { using var dbx = new WinSqlite(places); visits = dbx.HasTable("moz_historyvisits") ? dbx.Scalar("SELECT COUNT(*) FROM moz_historyvisits") : 0; }
                    catch { visits = -1; } // заето (Firefox работи)
                    if (visits != 0)
                    {
                        string pl = places;
                        res.Add((new TraceItem(ProgramDataScanner.CategoryHistory, label,
                            visits > 0 ? $"{places} – история ({visits} посещения), отметките остават" : $"{places} – история, отметките остават",
                            () => FirefoxClearHistory(pl)), ProgramDataKind.History));
                    }
                }
                AddFile(Path.Combine(prof, "formhistory.sqlite"), ProgramDataKind.History, label, res);
                AddFile(Path.Combine(prof, "sessionstore.jsonlz4"), ProgramDataKind.History, label, res);
                AddDirContents(Path.Combine(prof, "sessionstore-backups"), ProgramDataKind.History, label, ctx, res);
                foreach (var c in new[] { "cookies.sqlite", "cookies.sqlite-wal", "cookies.sqlite-shm", "webappsstore.sqlite" })
                    AddFile(Path.Combine(prof, c), ProgramDataKind.Cookies, label, res);
                AddDirContents(Path.Combine(prof, @"storage\default"), ProgramDataKind.Cookies, label, ctx, res);
                foreach (var pw in new[] { "logins.json", "logins-backup.json", "key4.db" })
                    AddFile(Path.Combine(prof, pw), ProgramDataKind.Passwords, label, res);
                // places.sqlite (отметките) и cert9.db – НЕ се трият като файлове.
            }
    }

    /// <summary>Маха историята от places.sqlite, без отметките (и местата, към които сочат).</summary>
    public static void FirefoxClearHistory(string places)
    {
        using var db = new WinSqlite(places);
        db.Exec("BEGIN");
        try
        {
            db.Exec("DELETE FROM moz_historyvisits");
            if (db.HasTable("moz_inputhistory")) db.Exec("DELETE FROM moz_inputhistory");
            var keep = db.HasTable("moz_bookmarks") ? "id NOT IN (SELECT fk FROM moz_bookmarks WHERE fk IS NOT NULL)" : "1=1";
            if (db.HasColumn("moz_places", "foreign_count")) keep += " AND foreign_count = 0";
            db.Exec($"DELETE FROM moz_places WHERE {keep}");
            var reset = "visit_count = 0, last_visit_date = NULL";
            if (db.HasColumn("moz_places", "frecency")) reset += ", frecency = 0";
            db.Exec($"UPDATE moz_places SET {reset}");
            if (db.HasTable("moz_origins") && db.HasColumn("moz_places", "origin_id"))
                db.Exec("DELETE FROM moz_origins WHERE id NOT IN (SELECT DISTINCT origin_id FROM moz_places WHERE origin_id IS NOT NULL)");
            db.Exec("COMMIT");
        }
        catch { try { db.Exec("ROLLBACK"); } catch { } throw; }
        db.Exec("VACUUM");
    }

    // ---- Общите записи ----

    private void Generic(KnownItem it, TraceContext ctx, string label, List<(TraceItem, ProgramDataKind)> res)
    {
        var kind = KindOf(it.Category);
        switch (it.Type)
        {
            case "dir-contents":
                foreach (var d in Expand(it.Path).Where(Directory.Exists)) AddDirContents(d, kind, label, ctx, res, it.Recommended);
                break;
            case "files":
                foreach (var d in Expand(it.Path).Where(Directory.Exists))
                    foreach (var pattern in it.Names)
                        foreach (var f in SafeFiles(d, pattern)) AddFile(f, kind, label, res, it.Recommended);
                break;
            case "regkey":
            {
                var rel = HkcuPath(it.Path);
                if (rel == null) break;
                using var k = _cu.OpenSubKey(rel);
                if (k == null || (k.ValueCount == 0 && k.SubKeyCount == 0)) break;
                string full = rel;
                res.Add((new TraceItem(ProgramDataScanner.CategoryOf(kind), label, it.Path, () => _cu.DeleteSubKeyTree(full, false))
                    { Recommended = it.Recommended }, kind));
                break;
            }
            case "regvalues":
            {
                var rel = HkcuPath(it.Path);
                if (rel == null) break;
                using var k = _cu.OpenSubKey(rel);
                if (k == null) break;
                foreach (var n in it.Names.Where(n => k.GetValue(n) != null))
                {
                    string full = rel, name = n;
                    res.Add((new TraceItem(ProgramDataScanner.CategoryOf(kind), label, $@"{it.Path}\{n}", () =>
                    {
                        using var w = _cu.OpenSubKey(full, writable: true);
                        w?.DeleteValue(name, false);
                    }) { Recommended = it.Recommended }, kind));
                }
                break;
            }
            case "ini-section":
                foreach (var f in Expand(it.Path).Where(File.Exists))
                    if (it.Section != null && IniSectionHasKeys(f, it.Section))
                    {
                        string file = f, sec = it.Section;
                        res.Add((new TraceItem(ProgramDataScanner.CategoryOf(kind), label, $"{f} [{sec}]", () => ClearIniSection(file, sec))
                            { Recommended = it.Recommended }, kind));
                    }
                break;
            case "xml-children":
                foreach (var f in Expand(it.Path).Where(File.Exists))
                    if (it.XPath != null && XmlHasChildren(f, it.XPath))
                    {
                        string file = f, xp = it.XPath;
                        res.Add((new TraceItem(ProgramDataScanner.CategoryOf(kind), label, $"{f} <{xp}>", () => ClearXmlChildren(file, xp))
                            { Recommended = it.Recommended }, kind));
                    }
                break;
        }
    }

    private string? HkcuPath(string path)
    {
        const string p = @"HKCU\";
        return path.StartsWith(p, StringComparison.OrdinalIgnoreCase) ? cuPrefix + path[p.Length..] : null; // само HKCU
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        try { return Directory.EnumerateFiles(dir, pattern).ToList(); } catch { return []; }
    }

    private static bool IniSectionHasKeys(string file, string section)
    {
        bool inSec = false;
        foreach (var line in File.ReadLines(file))
        {
            var l = line.Trim();
            if (l.StartsWith('[')) { inSec = l.Equals($"[{section}]", StringComparison.OrdinalIgnoreCase); continue; }
            if (inSec && l.Contains('=') && !l.EndsWith('=')) return true;
        }
        return false;
    }

    /// <summary>Маха редовете в секцията (заглавието остава).</summary>
    public static void ClearIniSection(string file, string section)
    {
        var enc = new UTF8Encoding(File.ReadAllBytes(file).AsSpan().StartsWith((byte[])[0xEF, 0xBB, 0xBF]));
        var lines = File.ReadAllLines(file);
        var outLines = new List<string>();
        bool inSec = false;
        foreach (var line in lines)
        {
            var l = line.Trim();
            if (l.StartsWith('[')) inSec = l.Equals($"[{section}]", StringComparison.OrdinalIgnoreCase);
            else if (inSec && l.Length > 0) continue;
            outLines.Add(line);
        }
        File.WriteAllLines(file, outLines, enc);
    }

    private static XElement? XmlNode(XDocument x, string path)
    {
        var parts = path.Split('/');
        XElement? e = x.Root?.Name.LocalName == parts[0] ? x.Root : null;
        foreach (var p in parts.Skip(1)) e = e?.Element(p);
        return e;
    }

    private static bool XmlHasChildren(string file, string path)
    {
        try { return XmlNode(XDocument.Load(file), path)?.HasElements == true; } catch { return false; }
    }

    /// <summary>Маха всички вложени елементи (напр. &lt;File&gt; в &lt;History&gt; на Notepad++); самият елемент и атрибутите му остават.</summary>
    public static void ClearXmlChildren(string file, string path)
    {
        var x = XDocument.Load(file, LoadOptions.PreserveWhitespace);
        XmlNode(x, path)?.Elements().Remove();
        x.Save(file);
    }

    // ---- За „Общо почистване“ ----

    /// <summary>Кешът на всички браузъри + последните файлове на вградените програми на Windows.</summary>
    public List<TraceItem> GeneralItems(TraceContext ctx)
    {
        var res = new List<TraceItem>();
        foreach (var k in _db.Programs.Where(k => k.Kind is "chromium" or "firefox"))
        {
            bool run = Running(k);
            foreach (var (t, kind) in FindFor(k, ctx, run, k.Name).Where(x => x.Item2 == ProgramDataKind.Cache))
                res.Add(new TraceItem(CategoryBrowserCache, k.Name, t.Detail, t.Remove) { Size = t.Size, Recommended = t.Recommended });
        }
        foreach (var k in _db.Programs.Where(k => k.Windows))
            foreach (var (t, _) in FindFor(k, ctx, Running(k), k.Name))
                res.Add(new TraceItem(CategoryWindowsApps, k.Name, t.Detail, t.Remove) { Size = t.Size, Recommended = t.Recommended });
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return res.Where(t => seen.Add(t.Detail)).ToList();
    }
}

/// <summary>„Общо почистване“: кешът на браузърите и последните файлове на Paint/WordPad (само в режим „всичко“).</summary>
public sealed class KnownGeneralSource(KnownFinder? finder = null) : ITraceSource
{
    public IEnumerable<TraceItem> Find(TraceContext ctx) =>
        ctx.Mode == TraceMode.All ? (finder ?? new KnownFinder(KnownDb.Load())).GeneralItems(ctx) : [];
}
