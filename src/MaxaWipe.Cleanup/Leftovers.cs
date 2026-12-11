using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace MaxaWipe.Cleanup;

/// <summary>Програмата, чиито остатъци търсим след деинсталиране.</summary>
/// <param name="UninstallKey">Записът в Uninstall: („HKCU“ / „HKLM64“ / „HKLM32“, път) или null.</param>
public sealed record UninstallTarget(string Name, string Publisher, string InstallDir = "", string PackageFamilyName = "",
    (string Hive, string Path)? UninstallKey = null);

/// <summary>Услугите на Windows (подменят се в тестовете).</summary>
public interface IServiceStore
{
    IEnumerable<(string Name, string ImagePath)> List();
    void StopAndDelete(string name);
}

/// <summary>Планираните задачи (подменят се в тестовете).</summary>
public interface ITaskStore
{
    IEnumerable<(string Path, string Command)> List();
    void Delete(string path);
}

/// <summary>Къде се търси. За истинския Windows – <see cref="ForWindows"/>; в тестовете – пробни ключове и папки.</summary>
public sealed class LeftoverEnvironment
{
    public required RegistryKey CurrentUser { get; init; }
    public required RegistryKey Machine64 { get; init; }
    public required RegistryKey Machine32 { get; init; }
    /// <summary>Префикс пред всички пътища в регистъра (в тестовете – пробният ключ).</summary>
    public string CuPrefix { get; init; } = "";
    public string Lm64Prefix { get; init; } = "";
    public string Lm32Prefix { get; init; } = "";

    public required IReadOnlyList<string> ProgramFilesDirs { get; init; }
    public required IReadOnlyList<string> DataRoots { get; init; }
    public required string PackagesRoot { get; init; }
    public required IReadOnlyList<string> ShortcutDirs { get; init; }
    /// <summary>Места, които НИКОГА не се трият (и всичко над тях).</summary>
    public required IReadOnlyList<string> Protected { get; init; }
    /// <summary>Папките на ДРУГИТЕ инсталирани програми – папка, която ги съдържа, не се пипа.</summary>
    public IReadOnlyList<string> OtherInstallDirs { get; init; } = [];
    public required IServiceStore Services { get; init; }
    public required ITaskStore Tasks { get; init; }

    public static LeftoverEnvironment ForWindows(IEnumerable<string> otherInstallDirs)
    {
        string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var win = F(Environment.SpecialFolder.Windows);
        var profile = F(Environment.SpecialFolder.UserProfile);
        return new()
        {
            CurrentUser = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64),
            Machine64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64),
            Machine32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32),
            ProgramFilesDirs = new[] { F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86),
                Path.Combine(F(Environment.SpecialFolder.LocalApplicationData), "Programs") }.Where(d => d.Length > 0).Distinct().ToList(),
            DataRoots = ProgramDataScanner.DefaultRoots().ToList(),
            PackagesRoot = Path.Combine(F(Environment.SpecialFolder.LocalApplicationData), "Packages"),
            ShortcutDirs = new[] { F(Environment.SpecialFolder.Programs), F(Environment.SpecialFolder.CommonPrograms),
                F(Environment.SpecialFolder.DesktopDirectory), F(Environment.SpecialFolder.CommonDesktopDirectory) }.Where(d => d.Length > 0).ToList(),
            Protected = new[]
            {
                win, Path.Combine(win, "System32"), Path.Combine(win, "SysWOW64"), Path.Combine(win, "WinSxS"),
                F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86),
                F(Environment.SpecialFolder.CommonProgramFiles), F(Environment.SpecialFolder.CommonProgramFilesX86),
                F(Environment.SpecialFolder.CommonApplicationData), Path.GetDirectoryName(profile)!, profile,
                F(Environment.SpecialFolder.ApplicationData), F(Environment.SpecialFolder.LocalApplicationData),
                Path.Combine(Path.GetDirectoryName(F(Environment.SpecialFolder.LocalApplicationData))!, "LocalLow"),
                Path.Combine(F(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                Path.Combine(F(Environment.SpecialFolder.CommonApplicationData), "Package Cache"),
                F(Environment.SpecialFolder.Programs), F(Environment.SpecialFolder.CommonPrograms),
                F(Environment.SpecialFolder.DesktopDirectory), F(Environment.SpecialFolder.CommonDesktopDirectory),
                F(Environment.SpecialFolder.MyDocuments),
            }.Where(d => d.Length > 0).ToList(),
            OtherInstallDirs = otherInstallDirs.ToList(),
            Services = new WindowsServices(),
            Tasks = new WindowsTasks(Path.Combine(win, "System32", "Tasks")),
        };
    }
}

/// <summary>
/// MaxaWipe (стъпка 4): остатъците на програма след деинсталиране. Нищо не трие – връща следи за прегледа „на сухо“.
/// Сигурно (☑): папката на инсталацията, папки/ключове с точното име на програмата, записи, които сочат файл в
/// папката на инсталацията (автостарт, App Paths, контекстно меню, COM, услуги, задачи, преки пътища).
/// Съмнително (☐): асоциации на файлове (ProgID). Защитени места, общи компоненти и папки на други програми – никога.
/// </summary>
public sealed class LeftoverFinder(LeftoverEnvironment env)
{
    public const string CatFolders = "Остатък – папки и файлове";
    public const string CatRegistry = "Остатък – регистър";
    public const string CatAutostart = "Остатък – автостарт";
    public const string CatShortcuts = "Остатък – преки пътища";
    public const string CatShell = "Остатък – контекстно меню и COM";
    public const string CatServices = "Остатък – услуги";
    public const string CatTasks = "Остатък – планирани задачи";
    public const string CatShared = "Общо – не се пипа";

    private static readonly Regex SharedComponent = new(@"Visual C\+\+|\.NET|DirectX|Windows SDK|Windows Software Development|Redistributable|Runtime",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly LeftoverEnvironment _env = env;

    /// <summary>Общ компонент (Visual C++, .NET, Runtime…) – за предупреждението при групово деинсталиране.</summary>
    public static bool IsSharedComponent(string name) => SharedComponent.IsMatch(name);

    public List<TraceItem> Find(UninstallTarget t, TraceContext ctx)
    {
        var items = new List<TraceItem>();
        if (t.UninstallKey is var (hive, path)) AddUninstallKey(hive, path, items);

        // Общи компоненти (Visual C++, .NET …): само записът в Uninstall, нищо друго.
        if (SharedComponent.IsMatch(t.Name))
        {
            items.Add(new TraceItem(CatShared, t.Name, "общ компонент – ползват го и други програми; остатъците не се търсят", () => { }) { ReportOnly = true });
            return items;
        }

        var dir = SafeInstallDir(t.InstallDir, items);
        Folders(t, dir, ctx, items);
        SoftwareKeys(t, items);
        if (dir != null)
        {
            Autostart(dir, items);
            AppPaths(dir, items);
            Shell(dir, items);
            Shortcuts(dir, items);
            Services(dir, items);
            Tasks(dir, items);
        }
        return items;
    }

    // ---- Защити ----

    private static string N(string p) => p.Replace('/', '\\').TrimEnd('\\');

    /// <summary>Защитено: самото място или нещо НАД него (напр. „C:\Program Files“ или „C:\“).</summary>
    public bool IsProtected(string path)
    {
        var p = N(Environment.ExpandEnvironmentVariables(path));
        if (p.Length <= 3) return true; // корен на диск
        return _env.Protected.Any(x => x.Length > 0 && (N(x).Equals(p, StringComparison.OrdinalIgnoreCase) ||
                                                       N(x).StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Папката съдържа (или е) папката на друга инсталирана програма.</summary>
    public bool HoldsOtherProgram(string path)
    {
        var p = N(path);
        return _env.OtherInstallDirs.Any(o => o.Length > 3 && (N(o).Equals(p, StringComparison.OrdinalIgnoreCase) ||
                                                              N(o).StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    private string? SafeInstallDir(string installDir, List<TraceItem> items)
    {
        var d = N(Environment.ExpandEnvironmentVariables(installDir.Trim().Trim('"')));
        if (d.Length <= 3) return null;
        if (IsProtected(d) || HoldsOtherProgram(d))
        {
            items.Add(new TraceItem(CatShared, d, "папката е обща или системна – не се пипа", () => { }) { ReportOnly = true });
            return null;
        }
        return d;
    }

    private static bool Refers(string? text, string dir) =>
        text != null && Environment.ExpandEnvironmentVariables(text).Replace('/', '\\')
            .Contains(dir + "\\", StringComparison.OrdinalIgnoreCase);

    // ---- Папки ----

    private void Folders(UninstallTarget t, string? dir, TraceContext ctx, List<TraceItem> items)
    {
        var cands = new List<string>();
        if (dir != null && Directory.Exists(dir)) cands.Add(dir);
        var scanner = new ProgramDataScanner(_env.ProgramFilesDirs.Concat(_env.DataRoots), _env.PackagesRoot);
        cands.AddRange(scanner.ProgramFolders(new ProgramRef(t.Name, t.Publisher)));
        if (t.PackageFamilyName.Length > 0)
        {
            var pkg = Path.Combine(_env.PackagesRoot, t.PackageFamilyName);
            if (Directory.Exists(pkg)) cands.Add(pkg);
        }
        var done = new List<string>();
        foreach (var c in cands.Select(N).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (done.Any(d => c.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase))) continue;
            if (IsProtected(c) || HoldsOtherProgram(c))
            {
                items.Add(new TraceItem(CatShared, c, "обща папка (има и друга програма или е системна) – не се пипа", () => { }) { ReportOnly = true });
                continue;
            }
            done.RemoveAll(d => d.StartsWith(c + "\\", StringComparison.OrdinalIgnoreCase));
            done.Add(c);
        }
        foreach (var c in done)
        {
            string folder = c;
            items.Add(new TraceItem(CatFolders, Path.GetDirectoryName(c) ?? c, c, () => DeleteFolder(folder, ctx.Secure))
                { Size = FileTools.Measure(c).Size });
        }
    }

    /// <summary>Трие папката (заетите файлове – при рестарт); после и празната папка на издателя над нея.</summary>
    private void DeleteFolder(string folder, bool secure)
    {
        int pending = 0, failed = 0;
        try { FileTools.Delete(folder, secure); }
        catch (IOException)
        {
            // Заетите файлове – за изтриване при рестарт (иска админ права). Ако и това не стане – грешка, не „успех“.
            foreach (var f in SafeFiles(folder))
                if (MoveFileEx(f, null, 0x4)) pending++; else failed++;
            if (Directory.Exists(folder) && !MoveFileEx(folder, null, 0x4)) failed++;
        }
        if (failed > 0) throw new IOException($"заети и не могат да се отложат за рестарт: {failed}");
        var parent = Path.GetDirectoryName(folder);
        if (parent != null && !IsProtected(parent) && !HoldsOtherProgram(parent) && Directory.Exists(parent) &&
            !Directory.EnumerateFileSystemEntries(parent).Any())
            try { Directory.Delete(parent); } catch { }
        if (pending > 0) throw new PendingRebootException(folder);
    }

    private static IEnumerable<string> SafeFiles(string dir)
    {
        try { return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList(); }
        catch { return []; }
    }

    // ---- Регистър ----

    private (RegistryKey Root, string Prefix, string Label) Hive(string hive) => hive switch
    {
        "HKCU" => (_env.CurrentUser, _env.CuPrefix, "HKCU"),
        "HKLM32" => (_env.Machine32, _env.Lm32Prefix, @"HKLM (32)"),
        _ => (_env.Machine64, _env.Lm64Prefix, "HKLM"),
    };

    private static readonly string[] Hives = ["HKCU", "HKLM64", "HKLM32"];

    private void AddUninstallKey(string hive, string path, List<TraceItem> items)
    {
        var (root, prefix, label) = Hive(hive);
        string full = prefix + path;
        using var k = root.OpenSubKey(full);
        if (k == null) return;
        items.Add(new TraceItem(CatRegistry, label, $@"{label}\{path}", () => root.DeleteSubKeyTree(full, false)));
    }

    private void SoftwareKeys(UninstallTarget t, List<TraceItem> items)
    {
        var names = ProgramDataScanner.NameVariants(t.Name, t.Publisher);
        var pubs = ProgramDataScanner.PublisherVariants(t.Publisher);
        foreach (var h in Hives)
        {
            var (root, prefix, label) = Hive(h);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in names)
            {
                foreach (var rel in pubs.Select(p => $@"Software\{p}\{n}").Prepend($@"Software\{n}"))
                {
                    using var k = root.OpenSubKey(prefix + rel);
                    if (k == null || !seen.Add(rel)) continue;
                    string full = prefix + rel;
                    string pubKey = Path.GetDirectoryName(full)!;
                    items.Add(new TraceItem(CatRegistry, label, $@"{label}\{rel}", () =>
                    {
                        root.DeleteSubKeyTree(full, false);
                        // Празният ключ на издателя (Software\Издател) – също.
                        if (!pubKey.EndsWith(@"\Software", StringComparison.OrdinalIgnoreCase) &&
                            !pubKey.Equals("Software", StringComparison.OrdinalIgnoreCase))
                        {
                            using var pk = root.OpenSubKey(pubKey);
                            if (pk != null && pk.SubKeyCount == 0 && pk.ValueCount == 0) { pk.Close(); root.DeleteSubKey(pubKey, false); }
                        }
                    }));
                }
            }
        }
    }

    private void Autostart(string dir, List<TraceItem> items)
    {
        foreach (var h in Hives)
        {
            var (root, prefix, label) = Hive(h);
            foreach (var rel in new[] { @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\RunOnce" })
            {
                using var k = root.OpenSubKey(prefix + rel);
                if (k == null) continue;
                foreach (var v in k.GetValueNames())
                {
                    if (!Refers(k.GetValue(v) as string, dir)) continue;
                    string full = prefix + rel, name = v;
                    items.Add(new TraceItem(CatAutostart, $@"{label}\{rel}", v, () =>
                    {
                        using var w = root.OpenSubKey(full, writable: true);
                        w?.DeleteValue(name, false);
                    }));
                }
            }
        }
    }

    private void AppPaths(string dir, List<TraceItem> items)
    {
        foreach (var h in Hives)
        {
            var (root, prefix, label) = Hive(h);
            var rel = @"Software\Microsoft\Windows\CurrentVersion\App Paths";
            using var k = root.OpenSubKey(prefix + rel);
            if (k == null) continue;
            foreach (var s in k.GetSubKeyNames())
            {
                using var sk = k.OpenSubKey(s);
                if (sk == null || !(Refers(sk.GetValue("") as string, dir) || Refers((sk.GetValue("Path") as string) + "\\", dir))) continue;
                string full = $@"{prefix}{rel}\{s}";
                items.Add(new TraceItem(CatShell, $@"{label}\App Paths", s, () => root.DeleteSubKeyTree(full, false)));
            }
        }
    }

    private static readonly string[] VerbParents = ["*", "Directory", @"Directory\Background", "Folder", "Drive", "AllFilesystemObjects"];

    private void Shell(string dir, List<TraceItem> items)
    {
        foreach (var h in Hives)
        {
            var (root, prefix, label) = Hive(h);
            var classes = prefix + @"Software\Classes";
            using var cls = root.OpenSubKey(classes);
            if (cls == null) continue;

            // 1) Команди в контекстното меню („Отвори с …“): Classes\*\shell\<команда>\command.
            foreach (var parent in VerbParents)
            {
                using var shell = cls.OpenSubKey($@"{parent}\shell");
                if (shell == null) continue;
                foreach (var verb in shell.GetSubKeyNames())
                {
                    using var cmd = shell.OpenSubKey($@"{verb}\command");
                    if (!Refers(cmd?.GetValue("") as string, dir)) continue;
                    string full = $@"{classes}\{parent}\shell\{verb}";
                    items.Add(new TraceItem(CatShell, $@"{label}\Classes\{parent}\shell", verb, () => root.DeleteSubKeyTree(full, false)));
                }
            }

            // 2) COM обекти (разширения на Explorer и др.), чийто файл е в папката на програмата.
            var clsids = new List<string>();
            using (var clsid = cls.OpenSubKey("CLSID"))
                if (clsid != null)
                    foreach (var id in clsid.GetSubKeyNames())
                    {
                        using var srv = clsid.OpenSubKey($@"{id}\InprocServer32") ?? clsid.OpenSubKey($@"{id}\LocalServer32");
                        if (!Refers(srv?.GetValue("") as string, dir)) continue;
                        clsids.Add(id);
                        string full = $@"{classes}\CLSID\{id}";
                        items.Add(new TraceItem(CatShell, $@"{label}\Classes\CLSID", id, () => root.DeleteSubKeyTree(full, false)));
                    }

            // 3) Регистрациите на тези COM обекти като разширения (ContextMenuHandlers и др.).
            if (clsids.Count > 0)
                foreach (var parent in VerbParents)
                {
                    using var shellex = cls.OpenSubKey($@"{parent}\shellex");
                    if (shellex == null) continue;
                    foreach (var kind in shellex.GetSubKeyNames())
                    {
                        using var kk = shellex.OpenSubKey(kind);
                        if (kk == null) continue;
                        foreach (var hnd in kk.GetSubKeyNames())
                        {
                            using var hk = kk.OpenSubKey(hnd);
                            var val = hk?.GetValue("") as string;
                            if (!clsids.Any(c => c.Equals(val, StringComparison.OrdinalIgnoreCase) || c.Equals(hnd, StringComparison.OrdinalIgnoreCase))) continue;
                            string full = $@"{classes}\{parent}\shellex\{kind}\{hnd}";
                            items.Add(new TraceItem(CatShell, $@"{label}\Classes\{parent}\shellex\{kind}", hnd, () => root.DeleteSubKeyTree(full, false)));
                        }
                    }
                }

            // 4) Асоциации на файлове (ProgID), които отварят файлове с програмата – съмнително (може да са общи).
            foreach (var progId in cls.GetSubKeyNames())
            {
                if (progId.StartsWith('.') || progId.StartsWith('{') || progId is "*" or "CLSID" or "Directory" or "Folder" or "Drive" or "AllFilesystemObjects") continue;
                using var cmd = cls.OpenSubKey($@"{progId}\shell\open\command");
                if (!Refers(cmd?.GetValue("") as string, dir)) continue;
                string full = $@"{classes}\{progId}";
                items.Add(new TraceItem(CatShell, $@"{label}\Classes", progId + " (асоциация на файлове)", () => root.DeleteSubKeyTree(full, false))
                    { Recommended = false });
            }
        }
    }

    // ---- Преки пътища, услуги, задачи ----

    private void Shortcuts(string dir, List<TraceItem> items)
    {
        foreach (var sd in _env.ShortcutDirs.Where(Directory.Exists))
        {
            IEnumerable<string> lnks;
            try { lnks = Directory.EnumerateFiles(sd, "*.lnk", SearchOption.AllDirectories).ToList(); }
            catch { continue; }
            foreach (var l in lnks)
            {
                string? target;
                try { target = RecentLinksSource.LocalPath(File.ReadAllBytes(l)); } catch { continue; }
                if (!Refers(target, dir)) continue;
                string file = l, root = sd;
                items.Add(new TraceItem(CatShortcuts, Path.GetDirectoryName(l)!, Path.GetFileName(l), () =>
                {
                    File.Delete(file);
                    // Празната папка в „Старт“ (но не самият „Programs“ / работният плот).
                    var parent = Path.GetDirectoryName(file)!;
                    if (!N(parent).Equals(N(root), StringComparison.OrdinalIgnoreCase) && !Directory.EnumerateFileSystemEntries(parent).Any())
                        Directory.Delete(parent);
                }));
            }
        }
    }

    private void Services(string dir, List<TraceItem> items)
    {
        foreach (var (name, image) in _env.Services.List())
        {
            if (!Refers(image, dir)) continue;
            string n = name;
            items.Add(new TraceItem(CatServices, "Services", n, () => _env.Services.StopAndDelete(n)));
        }
    }

    private void Tasks(string dir, List<TraceItem> items)
    {
        foreach (var (path, cmd) in _env.Tasks.List())
        {
            if (!Refers(cmd, dir)) continue;
            string p = path;
            items.Add(new TraceItem(CatTasks, "Task Scheduler", p, () => _env.Tasks.Delete(p)));
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string? newName, int flags);
}

/// <summary>Услугите на Windows: HKLM\SYSTEM\CurrentControlSet\Services (ImagePath); спиране и махане през SCM.</summary>
public sealed class WindowsServices : IServiceStore
{
    public IEnumerable<(string Name, string ImagePath)> List()
    {
        var res = new List<(string, string)>();
        using var lm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var s = lm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (s == null) return res;
        foreach (var n in s.GetSubKeyNames())
        {
            using var k = s.OpenSubKey(n);
            if (k?.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string ip) res.Add((n, ip));
        }
        return res;
    }

    public void StopAndDelete(string name)
    {
        IntPtr scm = OpenSCManager(null, null, 0xF003F);
        if (scm == IntPtr.Zero) throw new UnauthorizedAccessException("Service Control Manager");
        try
        {
            IntPtr svc = OpenService(scm, name, 0x10000 /* DELETE */ | 0x20 /* STOP */ | 0x4 /* QUERY_STATUS */);
            if (svc == IntPtr.Zero) throw new InvalidOperationException($"услугата {name} не се отваря ({Marshal.GetLastWin32Error()})");
            try
            {
                var st = new SERVICE_STATUS();
                ControlService(svc, 1 /* STOP */, ref st);
                for (int i = 0; i < 20 && QueryServiceStatus(svc, ref st) && st.dwCurrentState != 1 /* STOPPED */; i++) Thread.Sleep(250);
                if (!DeleteService(svc) && Marshal.GetLastWin32Error() != 1072 /* вече маркирана */)
                    throw new InvalidOperationException($"услугата {name} не се маха ({Marshal.GetLastWin32Error()})");
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS { public int dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode, dwServiceSpecificExitCode, dwCheckPoint, dwWaitHint; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenSCManager(string? m, string? db, int access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenService(IntPtr scm, string name, int access);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool ControlService(IntPtr svc, int control, ref SERVICE_STATUS st);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool QueryServiceStatus(IntPtr svc, ref SERVICE_STATUS st);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DeleteService(IntPtr svc);
    [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr h);
}

/// <summary>Планираните задачи: XML файловете в C:\Windows\System32\Tasks (само четене); махане – със schtasks.exe.</summary>
public sealed class WindowsTasks(string tasksDir) : ITaskStore
{
    public IEnumerable<(string Path, string Command)> List()
    {
        var res = new List<(string, string)>();
        if (!Directory.Exists(tasksDir)) return res;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(tasksDir, "*", SearchOption.AllDirectories).ToList(); }
        catch { return res; }
        foreach (var f in files)
        {
            try
            {
                var x = XDocument.Load(f);
                var cmds = x.Descendants().Where(e => e.Name.LocalName is "Command" or "Arguments" or "WorkingDirectory").Select(e => e.Value);
                res.Add((f[tasksDir.Length..], string.Join(" ", cmds)));
            }
            catch { }
        }
        return res;
    }

    public void Delete(string path)
    {
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", $"/Delete /TN \"{path}\" /F")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(15000);
        if (p.ExitCode != 0) throw new InvalidOperationException("schtasks: " + err.Trim());
    }
}
