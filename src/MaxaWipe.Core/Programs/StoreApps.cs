using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace MaxaWipe.Core.Programs;

/// <summary>
/// Приложенията от Microsoft Store на текущия потребител (както в „Настройки → Приложения“):
/// без рамки (framework), ресурсни пакети и системните приложения на Windows.
/// </summary>
public static class StoreApps
{
    public static List<InstalledProgram> Read()
    {
        var res = new List<InstalledProgram>();
        IEnumerable<Package> packages;
        try { packages = new PackageManager().FindPackagesForUser(string.Empty).ToList(); }
        catch (Exception) { return res; } // няма достъп или услугата не работи – без Store приложения
        foreach (var p in packages)
        {
            try
            {
                if (p.IsFramework || p.IsResourcePackage || p.IsBundle) continue;
                if (p.SignatureKind == PackageSignatureKind.System) continue;
                var name = p.DisplayName;
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = p.Id.Name;
                var v = p.Id.Version;
                string location = "", logo = "";
                try { location = p.InstalledLocation?.Path ?? ""; } catch { }
                try { logo = p.Logo?.LocalPath ?? ""; } catch { }
                res.Add(new InstalledProgram
                {
                    Id = "Store:" + p.Id.FullName,
                    Name = name,
                    Publisher = SafePublisher(p),
                    Version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                    InstallDate = p.InstalledDate.LocalDateTime,
                    InstallLocation = location,
                    Icon = logo,
                    Source = ProgramSource.Store,
                    PackageFamilyName = p.Id.FamilyName,
                    PackageFullName = p.Id.FullName,
                });
            }
            catch (Exception) { /* повреден пакет – пропуска се */ }
        }
        return res;
    }

    private static string SafePublisher(Package p)
    {
        try { return p.PublisherDisplayName ?? ""; } catch { return ""; }
    }
}
