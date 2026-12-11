using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;

namespace MaxaWipe.Core.Programs;

/// <summary>
/// Списъкът на инсталираните програми – по същите правила като „Програми и компоненти“ на Windows
/// (Uninstall в HKLM 64/32 и HKCU) + приложенията от Microsoft Store. Само чете.
/// </summary>
public static class InstalledPrograms
{
    public const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>
    /// Стъпка 10: записът е на самия MaxaWipe – по името („MaxaWipe“ / „MaxaWipe 1.0.0“) или по папката, от която
    /// работи програмата. Самият MaxaWipe не се деинсталира отвътре (би спрял по средата).
    /// </summary>
    public static bool IsMaxaWipe(InstalledProgram p, string? runningDir = null)
    {
        if (p.Name.Equals(AppInfo.Name, StringComparison.OrdinalIgnoreCase) ||
            p.Name.StartsWith(AppInfo.Name + " ", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrEmpty(runningDir) || p.InstallLocation.Length <= 3) return false;
        static string N(string d) => Path.GetFullPath(d).TrimEnd('\\');
        try { return N(p.InstallLocation).Equals(N(runningDir), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>Всички програми на компютъра (регистър + Store), подредени по име.</summary>
    public static List<InstalledProgram> ReadAll()
    {
        var list = new List<InstalledProgram>();
        using (var hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var hklm32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
        using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
            list.AddRange(ReadRegistry([(hklm64, UninstallPath, ProgramSource.Machine64),
                                        (hklm32, UninstallPath, ProgramSource.Machine32),
                                        (hkcu, UninstallPath, ProgramSource.User)]));
        list.AddRange(StoreApps.Read());
        return list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Чете ключовете Uninstall. Правилата на „Програми и компоненти“: има DisplayName; не е SystemComponent;
    /// не е обновление (ParentKeyName / ReleaseType); има UninstallString или е MSI. Еднакви име+версия – веднъж.
    /// </summary>
    public static List<InstalledProgram> ReadRegistry(IEnumerable<(RegistryKey Root, string Path, ProgramSource Source)> places)
    {
        var res = new List<InstalledProgram>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, path, source) in places)
        {
            using var un = root.OpenSubKey(path);
            if (un == null) continue;
            foreach (var sub in un.GetSubKeyNames())
            {
                using var k = un.OpenSubKey(sub);
                if (k == null) continue;
                var p = FromKey(k, sub, source);
                if (p == null) continue;
                var key = p.Name + "\u0001" + p.Version;
                if (!seen.TryGetValue(key, out int at)) { seen[key] = res.Count; res.Add(p); }
                else if (Completeness(p) > Completeness(res[at])) res[at] = p; // от двата еднакви – по-пълният
            }
        }
        return res;
    }

    private static int Completeness(InstalledProgram p) =>
        (p.EstimatedSize != null ? 1 : 0) + (p.InstallLocation.Length > 0 ? 1 : 0) + (p.Icon.Length > 0 ? 1 : 0) +
        (p.Publisher.Length > 0 ? 1 : 0) + (p.QuietUninstallString.Length > 0 ? 1 : 0);

    internal static InstalledProgram? FromKey(RegistryKey k, string keyName, ProgramSource source)
    {
        string S(string n) => (k.GetValue(n) as string ?? k.GetValue(n)?.ToString() ?? "").Trim();
        var name = S("DisplayName");
        if (name.Length == 0) return null;
        if (k.GetValue("SystemComponent") is int sc && sc == 1) return null;
        if (S("ParentKeyName").Length > 0 || S("ParentDisplayName").Length > 0) return null;
        var release = S("ReleaseType");
        if (release is "Update" or "Hotfix" or "Security Update" or "Service Pack") return null;
        bool msi = k.GetValue("WindowsInstaller") is int wi && wi == 1;
        var uninstall = S("UninstallString");
        if (uninstall.Length == 0 && !msi) return null;

        long? size = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : null;
        DateTime? date = DateTime.TryParseExact(S("InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        return new InstalledProgram
        {
            Id = $"{source}:{keyName}",
            Name = name,
            Publisher = S("Publisher"),
            Version = S("DisplayVersion"),
            InstallDate = date,
            EstimatedSize = size,
            InstallLocation = S("InstallLocation").Trim('"'),
            UninstallString = uninstall,
            QuietUninstallString = S("QuietUninstallString"),
            Icon = S("DisplayIcon"),
            IsMsi = msi,
            Source = source,
        };
    }

    /// <summary>Пътищата на всички работещи програми (за „програмата работи“). С админ права се виждат всички.</summary>
    public static List<string> RunningExePaths()
    {
        var res = new List<string>();
        foreach (var p in Process.GetProcesses())
        {
            try { var f = p.MainModule?.FileName; if (!string.IsNullOrEmpty(f)) res.Add(f); }
            catch { /* системни процеси – без достъп */ }
            finally { p.Dispose(); }
        }
        return res;
    }

    /// <summary>Работи ли нещо от папката на програмата (само ако папката е известна и не е цял диск).</summary>
    public static bool IsRunning(InstalledProgram p, IEnumerable<string> runningExe)
    {
        var dir = p.InstallLocation.TrimEnd('\\');
        if (dir.Length <= 3 || !Directory.Exists(dir)) return false;
        return runningExe.Any(e => e.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase));
    }
}
