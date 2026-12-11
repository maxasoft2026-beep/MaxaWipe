using System.Text.RegularExpressions;
using MaxaWipe.App.Settings;
using MaxaWipe.Cleanup;

namespace MaxaWipe.Tests;

/// <summary>Стъпка 9: настройките, изключенията, праговете и текстовете на новите прозорци.</summary>
public class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(SkeletonTests.FindRepoRoot(), "test-sandbox", "settings_" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    // ---- Настройки ----

    [Fact]
    public void Defaults_are_english_and_safe()
    {
        var s = new AppSettings();
        Assert.Equal("en", s.Language);
        Assert.Equal("system", s.Theme);
        Assert.False(s.SecureByDefault);
        Assert.Equal(24, s.TempMinAgeHours);
        Assert.Equal(1, s.UnknownMinSizeMb);
        Assert.Empty(s.Exclusions);
        Assert.True(s.RestorePointByDefault);
    }

    [Fact]
    public void Old_file_with_only_language_keeps_it_and_gets_defaults()
    {
        var s = AppSettings.Parse("""{ "Language": "bg" }""");
        Assert.Equal("bg", s.Language);
        Assert.Equal("system", s.Theme);
        Assert.Equal(24, s.TempMinAgeHours);
        Assert.True(s.RestorePointByDefault);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("null")]
    public void Empty_or_broken_file_gives_defaults(string json)
    {
        var s = AppSettings.Parse(json);
        Assert.Equal("en", s.Language);
        Assert.Equal(24, s.TempMinAgeHours);
    }

    [Fact]
    public void Invalid_values_are_normalized()
    {
        var s = AppSettings.Parse("""
        { "Language": "ru", "Theme": "pink", "TempMinAgeHours": 5, "UnknownMinSizeMb": 0,
          "Exclusions": ["", "C:\\", "  D:\\Keep  ", "d:\\keep", null] }
        """);
        Assert.Equal("en", s.Language);
        Assert.Equal("system", s.Theme);
        Assert.Equal(24, s.TempMinAgeHours);
        Assert.Equal(1, s.UnknownMinSizeMb);
        Assert.Equal(["D:\\Keep"], s.Exclusions);
    }

    [Fact]
    public void Round_trip_and_clone()
    {
        var s = new AppSettings { Language = "bg", Theme = "dark", SecureByDefault = true, TempMinAgeHours = 168,
            UnknownMinSizeMb = 100, Exclusions = [@"D:\Пазя"], RestorePointByDefault = false };
        var json = System.Text.Json.JsonSerializer.Serialize(s);
        var r = AppSettings.Parse(json);
        Assert.Equal(("bg", "dark", true, 168, 100, false), (r.Language, r.Theme, r.SecureByDefault, r.TempMinAgeHours, r.UnknownMinSizeMb, r.RestorePointByDefault));
        Assert.Equal([@"D:\Пазя"], r.Exclusions);
        var c = s.Clone();
        c.Exclusions.Add(@"E:\Друго");
        Assert.Single(s.Exclusions); // копието е отделно
    }

    // ---- Изключения ----

    private static TraceItem T(string location, string detail) => new("x", location, detail, () => { });

    [Fact]
    public void Path_of_item()
    {
        Assert.Equal(@"C:\A\Cache", Exclusions.PathOf(T("Програма", @"C:\A\Cache")));     // програма: пътят е в Detail
        Assert.Equal(@"C:\Temp\x.tmp", Exclusions.PathOf(T(@"C:\Temp", "x.tmp")));         // файл в папка
        Assert.Equal(@"C:\L\App\Cache", Exclusions.PathOf(T(@"C:\L\App\Cache", @"App\Cache"))); // непознат кеш
        Assert.Null(Exclusions.PathOf(T(@"HKCU\Software\X", "Value")));                     // регистър
    }

    [Fact]
    public void Excluded_folder_hides_itself_everything_inside_and_folders_that_contain_it()
    {
        var ex = new[] { @"C:\Users\U\AppData\Local\Keep" };
        Assert.True(Exclusions.IsExcluded(T(@"C:\Users\U\AppData\Local\Keep", "x"), ex));               // вътре
        Assert.True(Exclusions.IsExcluded(T("P", @"C:\Users\U\AppData\Local\Keep"), ex));               // самата
        Assert.True(Exclusions.IsExcluded(T("P", @"c:\users\u\appdata\local\keep\Cache"), ex));         // малки букви
        Assert.True(Exclusions.IsExcluded(T("P", @"C:\Users\U\AppData\Local"), ex));                    // съдържа я
        Assert.False(Exclusions.IsExcluded(T("P", @"C:\Users\U\AppData\Local\Keeper\Cache"), ex));      // само подобно име
        Assert.False(Exclusions.IsExcluded(T(@"HKCU\Software\Keep", "v"), ex));                         // регистър
        Assert.False(Exclusions.IsExcluded(T("P", @"D:\Other"), [@"C:\"]));                             // цял диск – не се приема
    }

    [Fact]
    public void Filter_keeps_order_and_others()
    {
        var items = new[] { T("P", @"C:\A\Cache"), T("P", @"C:\Keep\Cache"), T("P", @"C:\B\Logs") };
        Assert.Equal([@"C:\A\Cache", @"C:\B\Logs"], Exclusions.Filter(items, [@"C:\Keep"]).Select(i => i.Detail));
        Assert.Equal(3, Exclusions.Filter(items, []).Count);
    }

    [Fact]
    public void Exclusion_works_with_unknown_caches_and_temp_age()
    {
        // Непознат кеш в изключена папка не се предлага.
        var local = Path.Combine(_dir, "Local");
        foreach (var f in new[] { @"Keep\Cache\a.bin", @"Other\Cache\a.bin" })
        {
            var p = Path.Combine(local, f);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, new byte[5000]);
        }
        var found = new UnknownCacheSource([(local, "Local")], minSize: 1000).Find(TraceContext.ForAll());
        var shown = Exclusions.Filter(found, [Path.Combine(local, "Keep")]);
        Assert.Equal(@"Other\Cache", Assert.Single(shown).Detail);

        // Прагът за временните файлове: файл на 3 часа – отметнат при 1 ч, без отметка при 24 ч.
        var temp = Path.Combine(_dir, "Temp");
        Directory.CreateDirectory(temp);
        var tf = Path.Combine(temp, "x.tmp");
        File.WriteAllText(tf, "x");
        File.SetLastWriteTime(tf, DateTime.Now.AddHours(-3));
        bool Rec(int hours) => new TempFilesSource([(temp, TempFilesSource.CategoryUser)], TimeSpan.FromHours(hours))
            .Find(TraceContext.ForAll()).Single().Recommended;
        Assert.True(Rec(1));
        Assert.False(Rec(24));
    }

    // ---- Текстовете на новите прозорци ----

    [Fact]
    public void Help_sections_and_help_marks_have_texts_in_both_languages()
    {
        var app = Path.Combine(SkeletonTests.FindRepoRoot(), "src", "MaxaWipe.App");
        var en = Keys(Path.Combine(app, "Resources", "Strings.resx"));
        var bg = Keys(Path.Combine(app, "Resources", "Strings.bg.resx"));

        var help = File.ReadAllText(Path.Combine(app, "Views", "HelpWindow.xaml.cs"));
        var sections = Regex.Match(help, @"SectionKeys\s*=\s*\[(.*?)\]", RegexOptions.Singleline).Groups[1].Value;
        var keys = Regex.Matches(sections, "\"(\\w+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(10, keys.Count);
        foreach (var k in keys)
            foreach (var s in new[] { "_T", "_B" })
            {
                Assert.Contains("Guide_" + k + s, en);
                Assert.Contains("Guide_" + k + s, bg);
            }

        // (?) в XAML: <c:HelpMark Key="..."/>
        var marks = Directory.GetFiles(app, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"HelpMark Key=""(\w+)""")).Select(m => m.Groups[1].Value).Distinct();
        Assert.All(marks, k => Assert.True(en.Contains(k) && bg.Contains(k), $"Липсва (?) текст: {k}"));

        foreach (var k in new[] { "CredKind_Generic", "CredKind_Domain", "CredKind_Cert", "CredKind_Other" })
            Assert.True(en.Contains(k) && bg.Contains(k), k);
    }

    private static HashSet<string> Keys(string resx) =>
        System.Xml.Linq.XDocument.Load(resx).Root!.Elements("data").Select(e => (string)e.Attribute("name")!).ToHashSet();
}
