using System.Text;
using Microsoft.Win32;

namespace MaxaWipe.Cleanup;

/// <summary>Правилата на защитната стена (подменят се в тестовете).</summary>
public interface IFirewall
{
    /// <summary>(име на правилото, път до програмата).</summary>
    IEnumerable<(string Rule, string App)> List();
    /// <summary>Маха всички правила за тази програма.</summary>
    void DeleteForProgram(string appPath);
}

/// <summary>Къде се търсят следите от използването. За истинския Windows – <see cref="ForWindows"/>.</summary>
public sealed class UsageTraceEnvironment
{
    public required RegistryKey CurrentUser { get; init; }
    public required RegistryKey Machine { get; init; }
    public string CuPrefix { get; init; } = "";
    public string LmPrefix { get; init; } = "";
    public required string PrefetchDir { get; init; }
    public required string AutoDestDir { get; init; }
    public required string CustomDestDir { get; init; }
    public required IFirewall Firewall { get; init; }
    /// <summary>Познатите папки, с които UserAssist съкращава пътищата („{GUID}\…“).</summary>
    public required IReadOnlyDictionary<string, string> KnownFolders { get; init; }

    public static UsageTraceEnvironment ForWindows()
    {
        string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var recent = F(Environment.SpecialFolder.Recent);
        return new()
        {
            CurrentUser = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64),
            Machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64),
            PrefetchDir = Path.Combine(F(Environment.SpecialFolder.Windows), "Prefetch"),
            AutoDestDir = Path.Combine(recent, "AutomaticDestinations"),
            CustomDestDir = Path.Combine(recent, "CustomDestinations"),
            Firewall = new WindowsFirewall(),
            KnownFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = F(Environment.SpecialFolder.ProgramFiles),
                ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = F(Environment.SpecialFolder.ProgramFilesX86),
                ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = F(Environment.SpecialFolder.Windows),
                ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = F(Environment.SpecialFolder.System),
                ["{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"] = F(Environment.SpecialFolder.SystemX86),
                ["{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"] = F(Environment.SpecialFolder.LocalApplicationData),
                ["{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}"] = F(Environment.SpecialFolder.ApplicationData),
                ["{5E6C858F-0E22-4760-9AFE-EA3317B67173}"] = F(Environment.SpecialFolder.UserProfile),
            },
        };
    }
}

/// <summary>
/// MaxaWipe (стъпка 5, „Почисти и деинсталирай“): следите, че програмата е била ползвана – Windows ги пази и
/// след деинсталирането. Маха се САМО каквото сочи файл от папката на тази програма (или .pf с името на exe-то ѝ).
/// Сигурно: Prefetch, UserAssist, MUICache, Compatibility Assistant / Layers, CustomDestinations, защитната стена.
/// Съмнително: AutomaticDestinations (в тях са файловете, отваряни с програмата, а не самата тя).
/// </summary>
public sealed class UsageTraceFinder(UsageTraceEnvironment env)
{
    public const string Category = "Следи от използването";
    private readonly UsageTraceEnvironment _env = env;

    /// <param name="installDir">Папката на програмата (вече може да я няма).</param>
    /// <param name="exeNames">Имената на exe файловете ѝ (събрани ПРЕДИ деинсталирането).</param>
    public List<TraceItem> Find(string installDir, IReadOnlyCollection<string> exeNames)
    {
        var items = new List<TraceItem>();
        var dir = installDir.Trim().Trim('"').TrimEnd('\\');
        bool dirOk = dir.Length > 3;
        Prefetch(exeNames, items);
        if (!dirOk) return items;
        UserAssist(dir, items);
        ValueNamesWithPath($@"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", "MUICache", dir, items, cu: true, stripSuffix: true);
        ValueNamesWithPath($@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store", "Compatibility Assistant", dir, items, cu: true);
        ValueNamesWithPath($@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers", "AppCompatFlags\\Layers (HKCU)", dir, items, cu: true);
        ValueNamesWithPath($@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers", "AppCompatFlags\\Layers (HKLM)", dir, items, cu: false);
        JumpLists(dir, items);
        Firewall(dir, items);
        return items;
    }

    private static bool Under(string? path, string dir) =>
        path != null && Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')).Replace('/', '\\')
            .StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase);

    private void Prefetch(IReadOnlyCollection<string> exeNames, List<TraceItem> items)
    {
        if (exeNames.Count == 0 || !Directory.Exists(_env.PrefetchDir)) return;
        List<string> files;
        try { files = Directory.EnumerateFiles(_env.PrefetchDir, "*.pf").ToList(); }
        catch (UnauthorizedAccessException) { return; }
        var prefixes = exeNames.Select(e => e.ToUpperInvariant() + "-").ToList();
        foreach (var f in files)
        {
            var n = Path.GetFileName(f).ToUpperInvariant();
            if (!prefixes.Any(p => n.StartsWith(p))) continue;
            string file = f;
            items.Add(new TraceItem(Category, "Prefetch", Path.GetFileName(f), () => File.Delete(file)));
        }
    }

    /// <summary>ROT13 – UserAssist пази пътищата така.</summary>
    public static string Rot13(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            sb.Append(c switch
            {
                >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
                >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
                _ => c,
            });
        return sb.ToString();
    }

    /// <summary>„{GUID}\Издател\x.exe“ → „C:\Program Files\Издател\x.exe“.</summary>
    public string ExpandKnownFolder(string path)
    {
        if (path.StartsWith('{') && path.IndexOf('}') is int e and > 0 && _env.KnownFolders.TryGetValue(path[..(e + 1)], out var root))
            return root + path[(e + 1)..];
        return path;
    }

    private void UserAssist(string dir, List<TraceItem> items)
    {
        var rel = _env.CuPrefix + @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";
        using var ua = _env.CurrentUser.OpenSubKey(rel);
        if (ua == null) return;
        foreach (var g in ua.GetSubKeyNames())
        {
            var countPath = $@"{rel}\{g}\Count";
            using var k = _env.CurrentUser.OpenSubKey(countPath);
            if (k == null) continue;
            foreach (var v in k.GetValueNames())
            {
                var path = ExpandKnownFolder(Rot13(v));
                if (!Under(path, dir)) continue;
                string name = v, kp = countPath;
                items.Add(new TraceItem(Category, "UserAssist", path, () =>
                {
                    using var w = _env.CurrentUser.OpenSubKey(kp, writable: true);
                    w?.DeleteValue(name, false);
                }));
            }
        }
    }

    /// <summary>Ключове, в които ИМЕТО на стойността е пътят до exe-то (MUICache – с „.FriendlyAppName“ накрая).</summary>
    private void ValueNamesWithPath(string relPath, string label, string dir, List<TraceItem> items, bool cu, bool stripSuffix = false)
    {
        var root = cu ? _env.CurrentUser : _env.Machine;
        var full = (cu ? _env.CuPrefix : _env.LmPrefix) + relPath;
        using var k = root.OpenSubKey(full);
        if (k == null) return;
        foreach (var v in k.GetValueNames())
        {
            var path = v;
            if (stripSuffix)
            {
                int i = path.LastIndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (i > 0) path = path[..(i + 4)];
            }
            if (!Under(path, dir)) continue;
            string name = v;
            items.Add(new TraceItem(Category, label, v, () =>
            {
                using var w = root.OpenSubKey(full, writable: true);
                w?.DeleteValue(name, false);
            }));
        }
    }

    private void JumpLists(string dir, List<TraceItem> items)
    {
        var needle = Encoding.Unicode.GetBytes(dir + "\\");
        var needleUp = Encoding.Unicode.GetBytes((dir + "\\").ToUpperInvariant());
        foreach (var (folder, pattern, sure) in new[] { (_env.CustomDestDir, "*.customDestinations-ms", true), (_env.AutoDestDir, "*.automaticDestinations-ms", false) })
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var f in Directory.EnumerateFiles(folder, pattern))
            {
                byte[] d;
                try { d = File.ReadAllBytes(f); } catch { continue; }
                var text = Encoding.Unicode.GetString(d, 0, d.Length & ~1);
                if (text.IndexOf(dir + "\\", StringComparison.OrdinalIgnoreCase) < 0 &&
                    d.AsSpan().IndexOf(needle) < 0 && d.AsSpan().IndexOf(needleUp) < 0) continue;
                string file = f;
                items.Add(new TraceItem(Category, sure ? "Jump List (задачите на програмата)" : "Jump List (файлове, отваряни с нея)",
                    Path.GetFileName(f), () => File.Delete(file)) { Recommended = sure });
            }
        }
    }

    private void Firewall(string dir, List<TraceItem> items)
    {
        IEnumerable<(string Rule, string App)> rules;
        try { rules = _env.Firewall.List().ToList(); } catch { return; }
        foreach (var g in rules.Where(r => Under(r.App, dir)).GroupBy(r => r.App, StringComparer.OrdinalIgnoreCase))
        {
            string app = g.Key;
            items.Add(new TraceItem(Category, "Защитна стена", $"{app} ({g.Count()} правила)", () => _env.Firewall.DeleteForProgram(app)));
        }
    }
}

/// <summary>Правилата на защитната стена на Windows: четене от регистъра (App=…), махане с netsh за цялата програма.</summary>
public sealed class WindowsFirewall : IFirewall
{
    public IEnumerable<(string Rule, string App)> List()
    {
        var res = new List<(string, string)>();
        using var lm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var k = lm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules");
        if (k == null) return res;
        foreach (var v in k.GetValueNames())
        {
            if (k.GetValue(v) is not string s) continue;
            var app = s.Split('|').FirstOrDefault(p => p.StartsWith("App=", StringComparison.OrdinalIgnoreCase));
            if (app != null) res.Add((v, app[4..]));
        }
        return res;
    }

    public void DeleteForProgram(string appPath)
    {
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("netsh.exe",
                $"advfirewall firewall delete rule name=all program=\"{Environment.ExpandEnvironmentVariables(appPath)}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
        if (p.ExitCode != 0) throw new InvalidOperationException("netsh: " + output.Trim());
    }
}
