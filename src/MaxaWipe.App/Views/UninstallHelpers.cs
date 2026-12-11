using System.IO;
using MaxaWipe.Core.Programs;
using MaxaWipe.Core.Uninstall;

namespace MaxaWipe.App.Views;

/// <summary>Общото за единичното и груповото деинсталиране.</summary>
public static class UninstallHelpers
{
    /// <summary>
    /// Папката на програмата: InstallLocation, иначе папката на иконата/деинсталатора – САМО ако е в Program Files
    /// или %LOCALAPPDATA%\Programs (не напр. C:\Windows\Installer или кеша на инсталаторите).
    /// </summary>
    public static string InstallDir(InstalledProgram p)
    {
        if (p.InstallLocation.Length > 3) return p.InstallLocation;
        string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var allowed = new[] { F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(F(Environment.SpecialFolder.LocalApplicationData), "Programs") }.Where(x => x.Length > 0).ToList();
        foreach (var src in new[] { p.Icon, p.UninstallString })
        {
            if (string.IsNullOrWhiteSpace(src) || src.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) continue;
            var file = UninstallerRunner.Split(src.Split(',')[0]).File;
            var d = Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(file));
            if (!string.IsNullOrEmpty(d) && allowed.Any(a => d.StartsWith(a + "\\", StringComparison.OrdinalIgnoreCase))) return d;
        }
        return "";
    }

    /// <summary>Стъпка 10: това е самият MaxaWipe (не се деинсталира отвътре).</summary>
    public static bool IsSelf(InstalledProgram p) => InstalledPrograms.IsMaxaWipe(p, AppContext.BaseDirectory);

    /// <summary>Записът в Uninstall във вида, който иска LeftoverFinder.</summary>
    public static (string, string)? UninstallKeyFor(InstalledProgram p)
    {
        if (p.IsStore) return null;
        var (hive, view, path) = UninstallerRunner.UninstallKey(p);
        return (hive == Microsoft.Win32.RegistryHive.CurrentUser ? "HKCU" : view == Microsoft.Win32.RegistryView.Registry32 ? "HKLM32" : "HKLM64", path);
    }

    /// <summary>Имената на exe файловете в папката на програмата (до 2 нива) – събират се ПРЕДИ деинсталирането (за Prefetch).</summary>
    public static List<string> ExeNames(string dir)
    {
        if (dir.Length <= 3 || !Directory.Exists(dir)) return [];
        try
        {
            var top = Directory.EnumerateFiles(dir, "*.exe");
            var sub = Directory.EnumerateDirectories(dir).SelectMany(d =>
            {
                try { return Directory.EnumerateFiles(d, "*.exe"); } catch { return []; }
            });
            return top.Concat(sub).Select(Path.GetFileName).OfType<string>()
                .Where(n => !n.StartsWith("unins", StringComparison.OrdinalIgnoreCase) && !n.StartsWith("uninst", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();
        }
        catch { return []; }
    }
}
