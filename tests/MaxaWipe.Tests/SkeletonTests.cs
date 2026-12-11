using System.Xml.Linq;
using MaxaWipe.Core;

namespace MaxaWipe.Tests;

public class SkeletonTests
{
    [Fact]
    public void Version_IsSet()
    {
        Assert.True(AppInfo.Version >= new Version(0, 1, 0));
        Assert.Equal("MaxaWipe", AppInfo.Name);
        Assert.Equal("by MaxaSoft", AppInfo.Signature);
    }

    [Fact]
    public void Resources_BgAndEn_HaveSameKeys_AndNoEmptyValues()
    {
        var dir = Path.Combine(FindRepoRoot(), "src", "MaxaWipe.App", "Resources");
        var en = ReadResx(Path.Combine(dir, "Strings.resx"));
        var bg = ReadResx(Path.Combine(dir, "Strings.bg.resx"));

        Assert.NotEmpty(en);
        Assert.Equal(en.Keys.OrderBy(k => k), bg.Keys.OrderBy(k => k));
        Assert.All(en, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"EN празно: {kv.Key}"));
        Assert.All(bg, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"BG празно: {kv.Key}"));
    }

    [Fact]
    public void Resources_AllKeysUsedInXamlExist()
    {
        // Всеки {l:T Ключ} в XAML трябва да има превод (иначе в прозореца излиза „[Ключ]“).
        var root = FindRepoRoot();
        var en = ReadResx(Path.Combine(root, "src", "MaxaWipe.App", "Resources", "Strings.resx"));
        var used = Directory.GetFiles(Path.Combine(root, "src", "MaxaWipe.App"), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), @"\{l:T (\w+)\}"))
            .Select(m => m.Groups[1].Value)
            .Distinct();
        Assert.All(used, k => Assert.True(en.ContainsKey(k), $"Липсва превод: {k}"));
    }

    [Fact]
    public void Resources_AllKeysUsedInCodeExist()
    {
        // Loc.Instance["Ключ"], Loc.Instance.Format("Ключ", …) и имената/обясненията на видовете следи (Cat_/Help_).
        var root = FindRepoRoot();
        var app = Path.Combine(root, "src", "MaxaWipe.App");
        var en = ReadResx(Path.Combine(app, "Resources", "Strings.resx"));
        var code = string.Join("\n", Directory.GetFiles(app, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")).Select(File.ReadAllText));
        var used = System.Text.RegularExpressions.Regex.Matches(code, @"Loc\.Instance(?:\[|\.Format\()""(\w+)""(?!\s*\+)")
            .Select(m => m.Groups[1].Value).ToList(); // без „"Cat_" + k“ – те се проверяват по-долу
        var nodes = File.ReadAllText(Path.Combine(app, "General", "CleanupNodes.cs"));
        foreach (var k in System.Text.RegularExpressions.Regex.Matches(nodes, @"\] = ""(\w+)""").Select(m => m.Groups[1].Value).Append("Office"))
        {
            used.Add("Cat_" + k);
            used.Add("Help_" + k);
        }
        Assert.True(used.Count > 40);
        Assert.All(used.Distinct(), k => Assert.True(en.ContainsKey(k), $"Липсва превод: {k}"));
    }

    [Fact]
    public void Icon_Exists_WithAllSizes()
    {
        var ico = Path.Combine(FindRepoRoot(), "src", "MaxaWipe.App", "Assets", "maxawipe.ico");
        var data = File.ReadAllBytes(ico);
        Assert.Equal(0, BitConverter.ToUInt16(data, 0));
        Assert.Equal(1, BitConverter.ToUInt16(data, 2));      // 1 = икона
        Assert.True(BitConverter.ToUInt16(data, 4) >= 8);     // 16 … 256 px
    }

    private static Dictionary<string, string> ReadResx(string path) =>
        XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? "");

    internal static string FindRepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "MaxaWipe.sln")))
            d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("Не е намерен MaxaWipe.sln");
    }
}
