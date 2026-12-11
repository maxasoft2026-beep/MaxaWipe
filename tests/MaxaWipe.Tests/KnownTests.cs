using System.Text.Json;
using MaxaWipe.Cleanup;
using MaxaWipe.Cleanup.Known;
using Microsoft.Win32;
using Xunit.Abstractions;

namespace MaxaWipe.Tests;

/// <summary>Познатата база (стъпка 6) – САМО с пробни профили, пробен регистър и пробни файлове.</summary>
public class KnownTests(ITestOutputHelper log) : IDisposable
{
    private readonly string _reg = @"Software\MaxaWipeTest_" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _dir = Path.Combine(SkeletonTests.FindRepoRoot(), "test-sandbox", "known_" + Guid.NewGuid().ToString("N")[..8]);
    private static readonly RegistryKey HKCU = Registry.CurrentUser;

    public void Dispose()
    {
        HKCU.DeleteSubKeyTree(_reg, false);
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static void F(string path, string text = "данни") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    private KnownFinder Finder(string json, bool running = false) =>
        new(KnownDb.Parse(json), HKCU, _reg + @"\", _ => running);

    private static string J(object o) => JsonSerializer.Serialize(o);

    [Fact]
    public void BuiltInDb_LoadsAndIsValid()
    {
        var db = KnownDb.Load();
        Assert.True(db.Programs.Count >= 15);
        var types = new[] { "files", "dir-contents", "regkey", "regvalues", "ini-section", "xml-children" };
        var cats = new[] { "cache", "history", "cookies", "passwords", "logs" };
        foreach (var p in db.Programs)
        {
            Assert.False(string.IsNullOrEmpty(p.Id));
            Assert.NotEmpty(p.Match);
            if (p.Kind is "chromium" or "firefox") Assert.NotEmpty(p.Roots);
            Assert.All(p.Items, i => { Assert.Contains(i.Type, types); Assert.Contains(i.Category, cats); });
            Assert.All(p.Items.Where(i => i.Type.StartsWith("reg")), i => Assert.StartsWith(@"HKCU\", i.Path)); // само HKCU
        }
        // Viber: разговорите не се предлагат.
        Assert.DoesNotContain(db.Programs.Single(p => p.Id == "viber").Items, i => i.Category == "history");
    }

    [Fact]
    public void Matching_ExcludesLookAlikes()
    {
        var f = new KnownFinder(KnownDb.Load(), HKCU, _reg + @"\", _ => false);
        Assert.Equal(["edge"], f.For("Microsoft Edge").Select(k => k.Id));
        Assert.Empty(f.For("Microsoft Edge WebView2 Runtime"));
        Assert.Equal(["operagx"], f.For("Opera GX Stable").Select(k => k.Id));
        Assert.Equal(["opera"], f.For("Opera Stable 115.0").Select(k => k.Id));
        Assert.Equal(["firefox"], f.For("Mozilla Firefox (x64 bg)").Select(k => k.Id));
        Assert.Empty(f.For("Mozilla Maintenance Service"));
        Assert.Empty(f.For("Paint")); // вградените (Paint, WordPad) са само в „Общо почистване“
    }

    [Fact]
    public void Chromium_AllProfiles_ByCategory_BookmarksStay()
    {
        var root = Path.Combine(_dir, "Chrome", "User Data");
        foreach (var prof in new[] { "Default", "Profile 1" })
        {
            var p = Path.Combine(root, prof);
            F(Path.Combine(p, "Cache", "Cache_Data", "f_000001"), "кеш");
            F(Path.Combine(p, "History")); F(Path.Combine(p, "Visited Links")); F(Path.Combine(p, "Sessions", "Session_1"));
            F(Path.Combine(p, "Network", "Cookies")); F(Path.Combine(p, "Local Storage", "leveldb", "000003.log"));
            F(Path.Combine(p, "Login Data")); F(Path.Combine(p, "Web Data"));
            F(Path.Combine(p, "Bookmarks"), "{\"отметки\":1}"); F(Path.Combine(p, "Preferences"), "{}");
        }
        F(Path.Combine(root, "System Profile", "History")); // не е профил на потребителя
        var json = J(new { programs = new[] { new { id = "chrome", name = "Chrome", match = new[] { "Chrome" }, kind = "chromium", roots = new[] { root }, processes = new[] { "chrome" } } } });

        var found = Finder(json).Find("Google Chrome", TraceContext.ForAll());
        foreach (var (i, k) in found) log.WriteLine($"{k}: {i.Detail}");
        Assert.Equal(2, found.Count(x => x.Kind == ProgramDataKind.Cache));
        Assert.Equal(6, found.Count(x => x.Kind == ProgramDataKind.History));     // History, Visited Links, Sessions × 2
        Assert.Equal(4, found.Count(x => x.Kind == ProgramDataKind.Cookies));     // Cookies, Local Storage × 2
        Assert.Equal(4, found.Count(x => x.Kind == ProgramDataKind.Passwords));   // Login Data, Web Data × 2
        Assert.DoesNotContain(found, x => x.Item.Detail.Contains("Bookmarks") || x.Item.Detail.Contains("System Profile") || x.Item.Detail.EndsWith("Preferences"));

        // Само историята и кешът (бисквитките и паролите не са избрани).
        TraceCleaner.Execute(found.Where(x => x.Kind is ProgramDataKind.History or ProgramDataKind.Cache).Select(x => x.Item));
        var d = Path.Combine(root, "Default");
        Assert.False(File.Exists(Path.Combine(d, "History")));
        Assert.True(Directory.Exists(Path.Combine(d, "Cache")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(d, "Cache")));
        Assert.True(File.Exists(Path.Combine(d, "Bookmarks")));
        Assert.True(File.Exists(Path.Combine(d, "Network", "Cookies")));
        Assert.True(File.Exists(Path.Combine(d, "Login Data")));
    }

    [Fact]
    public void Chromium_Running_AllUnchecked()
    {
        var root = Path.Combine(_dir, "Edge", "User Data");
        F(Path.Combine(root, "Default", "History"));
        var json = J(new { programs = new[] { new { id = "edge", name = "Edge", match = new[] { "Edge" }, kind = "chromium", roots = new[] { root }, processes = new[] { "msedge" } } } });
        var found = Finder(json, running: true).Find("Microsoft Edge", TraceContext.ForAll());
        Assert.All(found, x => Assert.False(x.Item.Recommended));
    }

    [Fact]
    public void Firefox_HistoryRemoved_BookmarksStay_ProfilesFromIni()
    {
        var root = Path.Combine(_dir, "Mozilla", "Firefox");
        var local = Path.Combine(_dir, "Local", "Mozilla", "Firefox");
        var prof = Path.Combine(root, "Profiles", "abcd.default-release");
        Directory.CreateDirectory(prof);
        F(Path.Combine(root, "profiles.ini"), "[Profile0]\r\nName=default-release\r\nIsRelative=1\r\nPath=Profiles/abcd.default-release\r\n\r\n[General]\r\nVersion=2\r\n");
        F(Path.Combine(local, "Profiles", "abcd.default-release", "cache2", "entries", "X"), "кеш");
        F(Path.Combine(prof, "logins.json")); F(Path.Combine(prof, "key4.db")); F(Path.Combine(prof, "cookies.sqlite")); F(Path.Combine(prof, "formhistory.sqlite"));
        F(Path.Combine(prof, "cert9.db")); // сертификатите – не се пипат
        var places = Path.Combine(prof, "places.sqlite");
        using (var db = WinSqlite.Create(places))
        {
            db.Exec("CREATE TABLE moz_origins (id INTEGER PRIMARY KEY, host TEXT)");
            db.Exec("CREATE TABLE moz_places (id INTEGER PRIMARY KEY, url TEXT, visit_count INTEGER, last_visit_date INTEGER, frecency INTEGER, foreign_count INTEGER, origin_id INTEGER)");
            db.Exec("CREATE TABLE moz_historyvisits (id INTEGER PRIMARY KEY, place_id INTEGER)");
            db.Exec("CREATE TABLE moz_bookmarks (id INTEGER PRIMARY KEY, fk INTEGER, title TEXT)");
            db.Exec("CREATE TABLE moz_inputhistory (place_id INTEGER, input TEXT)");
            db.Exec("INSERT INTO moz_origins VALUES (1,'otmetka.bg'),(2,'poseten.bg')");
            db.Exec("INSERT INTO moz_places VALUES (1,'https://otmetka.bg/',5,123,100,1,1),(2,'https://poseten.bg/',3,456,50,0,2)");
            db.Exec("INSERT INTO moz_historyvisits VALUES (1,1),(2,1),(3,2)");
            db.Exec("INSERT INTO moz_bookmarks VALUES (1,1,'Моята отметка'),(2,NULL,'папка')");
            db.Exec("INSERT INTO moz_inputhistory VALUES (2,'pos')");
        }
        var json = J(new { programs = new[] { new { id = "firefox", name = "Firefox", match = new[] { "Firefox" }, kind = "firefox", roots = new[] { root }, localRoot = local, processes = new[] { "firefox" } } } });
        var found = Finder(json).Find("Mozilla Firefox", TraceContext.ForAll());
        foreach (var (i, k) in found) log.WriteLine($"{k}: {i.Detail}");
        Assert.Single(found, x => x.Kind == ProgramDataKind.Cache);
        Assert.Contains(found, x => x.Kind == ProgramDataKind.History && x.Item.Detail.Contains("3 посещения"));
        Assert.Equal(2, found.Count(x => x.Kind == ProgramDataKind.Passwords));
        Assert.DoesNotContain(found, x => x.Item.Detail.EndsWith("cert9.db"));

        TraceCleaner.Execute(found.Where(x => x.Kind == ProgramDataKind.History).Select(x => x.Item));
        using (var db = new WinSqlite(places))
        {
            Assert.Equal(0, db.Scalar("SELECT COUNT(*) FROM moz_historyvisits"));
            Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM moz_places"));                      // остава само отметнатото място
            Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM moz_places WHERE id=1 AND visit_count=0"));
            Assert.Equal(2, db.Scalar("SELECT COUNT(*) FROM moz_bookmarks"));                   // отметките – непокътнати
            Assert.Equal(0, db.Scalar("SELECT COUNT(*) FROM moz_inputhistory"));
            Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM moz_origins"));
        }
        Assert.False(File.Exists(Path.Combine(prof, "formhistory.sqlite")));
        Assert.True(File.Exists(Path.Combine(prof, "logins.json")));   // паролите не са избрани
        Assert.True(File.Exists(Path.Combine(prof, "cert9.db")));
    }

    [Fact]
    public void Generic_Registry_Ini_Xml()
    {
        using (var k = HKCU.CreateSubKey($@"{_reg}\Software\WinRAR\ArcHistory")!) { k.SetValue("0", @"D:\тайно.rar"); }
        using (var k = HKCU.CreateSubKey($@"{_reg}\Software\WinRAR\General")!) { k.SetValue("Настройка", 1); }
        using (var k = HKCU.CreateSubKey($@"{_reg}\Software\7-Zip\FM")!) { k.SetValue("FolderHistory", new byte[] { 1, 2 }); k.SetValue("ShowDots", 1); }
        var vlc = Path.Combine(_dir, "vlc", "vlc-qt-interface.ini");
        F(vlc, "[General]\r\nfiledialog-path=@Variant(x)\r\n\r\n[RecentsMRU]\r\nlist=file:///D:/film.mkv\r\ntimes=0\r\n\r\n[MainWindow]\r\nsize=1\r\n");
        var npp = Path.Combine(_dir, "npp", "config.xml");
        F(npp, "<?xml version=\"1.0\"?>\n<NotepadPlus>\n  <History nbMaxFile=\"10\">\n    <File filename=\"D:\\тайно.txt\" />\n  </History>\n  <GUIConfigs><GUIConfig name=\"x\">y</GUIConfig></GUIConfigs>\n</NotepadPlus>");
        var json = J(new { programs = new object[] {
            new { id = "winrar", name = "WinRAR", match = new[] { "WinRAR" }, processes = Array.Empty<string>(), items = new object[] {
                new { category = "history", type = "regkey", path = @"HKCU\Software\WinRAR\ArcHistory" },
                new { category = "history", type = "regkey", path = @"HKCU\Software\WinRAR\Nyama" } } },
            new { id = "7zip", name = "7-Zip", match = new[] { "7-Zip" }, processes = Array.Empty<string>(), items = new object[] {
                new { category = "history", type = "regvalues", path = @"HKCU\Software\7-Zip\FM", names = new[] { "FolderHistory", "CopyHistory" } } } },
            new { id = "vlc", name = "VLC", match = new[] { "VLC" }, processes = Array.Empty<string>(), items = new object[] {
                new { category = "history", type = "ini-section", path = vlc, section = "RecentsMRU" } } },
            new { id = "npp", name = "Notepad++", match = new[] { "Notepad++" }, processes = Array.Empty<string>(), items = new object[] {
                new { category = "history", type = "xml-children", path = npp, xpath = "NotepadPlus/History" } } },
            new { id = "bad", name = "Лошо", match = new[] { "Лошо" }, processes = Array.Empty<string>(), items = new object[] {
                new { category = "history", type = "regkey", path = @"HKLM\SOFTWARE\Microsoft" } } } } });
        var f = Finder(json);
        var all = new[] { "WinRAR", "7-Zip", "VLC media player", "Notepad++", "Лошо" }.SelectMany(n => f.Find(n, TraceContext.ForAll())).ToList();
        foreach (var (i, k) in all) log.WriteLine($"{k}: {i.Detail}");
        Assert.Equal(4, all.Count); // WinRAR ключ, 7-Zip стойност, VLC секция, Notepad++ история; HKLM – никога
        TraceCleaner.Execute(all.Select(x => x.Item));

        Assert.Null(HKCU.OpenSubKey($@"{_reg}\Software\WinRAR\ArcHistory"));
        Assert.NotNull(HKCU.OpenSubKey($@"{_reg}\Software\WinRAR\General"));
        using (var k = HKCU.OpenSubKey($@"{_reg}\Software\7-Zip\FM")!) { Assert.Null(k.GetValue("FolderHistory")); Assert.Equal(1, k.GetValue("ShowDots")); }
        var ini = File.ReadAllText(vlc);
        Assert.DoesNotContain("film.mkv", ini);
        Assert.Contains("[RecentsMRU]", ini);
        Assert.Contains("filedialog-path", ini);
        Assert.Contains("[MainWindow]", ini);
        var xml = File.ReadAllText(npp);
        Assert.DoesNotContain("тайно.txt", xml);
        Assert.Contains("nbMaxFile=\"10\"", xml);
        Assert.Contains("GUIConfig", xml);
    }

    /// <summary>САМО ЧЕТЕНЕ на истинския компютър: какво намира базата (брой и размер по вид – без пътища и съдържание).</summary>
    [Trait("Category", "DryRun")]
    [Fact]
    public void KnownOnThisComputer_CountsOnly_ReadOnly()
    {
        var f = new KnownFinder(KnownDb.Load());
        var names = MaxaWipe.Core.Programs.InstalledPrograms.ReadAll().Select(p => p.Name).Distinct().ToList();
        foreach (var n in names)
        {
            var kp = f.For(n);
            if (kp.Count == 0) continue;
            var found = f.Find(n, TraceContext.ForAll());
            log.WriteLine($"{n} → {string.Join(",", kp.Select(k => k.Id))}{(kp.Any(f.Running) ? " (работи)" : "")}: " +
                string.Join("; ", found.GroupBy(x => x.Kind).Select(g => $"{g.Key} {g.Count()} бр. {g.Sum(x => x.Item.Size) / 1048576.0:0.0} МБ")));
        }
        foreach (var t in f.GeneralItems(TraceContext.ForAll()).GroupBy(t => t.Category))
            log.WriteLine($"[общо] {t.Key}: {t.Count()} бр. {t.Sum(x => x.Size) / 1048576.0:0.0} МБ");
    }

    [Fact]
    public void Expand_WildcardFolders()
    {
        F(Path.Combine(_dir, "ViberPC", "QtWebEngine", "Default", "Cache", "a"));
        F(Path.Combine(_dir, "ViberPC", "QtWebEngine", "Other", "Cache", "b"));
        var r = KnownFinder.Expand(Path.Combine(_dir, "ViberPC", "QtWebEngine", "*", "Cache"));
        Assert.Equal(2, r.Count);
    }
}
