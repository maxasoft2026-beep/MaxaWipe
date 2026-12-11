using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using MaxaWipe.Core.Programs;
using Microsoft.Win32;

namespace MaxaWipe.Core.Uninstall;

/// <summary>Какво стана с деинсталатора.</summary>
public enum UninstallerOutcome
{
    /// <summary>Програмата вече я няма в списъка на Windows.</summary>
    Removed,
    /// <summary>Деинсталаторът приключи, но програмата още е в списъка (отказан, повреден…).</summary>
    StillInstalled,
    /// <summary>Няма деинсталатор или файлът му липсва.</summary>
    NoUninstaller,
    /// <summary>Деинсталаторът не можа да се пусне.</summary>
    StartFailed,
}

/// <summary>Резултатът от пускането на деинсталатора.</summary>
public sealed record UninstallRun(UninstallerOutcome Outcome, bool Silent, bool Reboot);

/// <summary>
/// Пуска собствения деинсталатор на програмата (обикновен .exe, MSI или Store) и чака да свърши – заедно с
/// процесите, които той пуска (много деинсталатори се копират във %TEMP% и веднага приключват).
/// </summary>
public static class UninstallerRunner
{
    private static readonly Regex Guid = new(@"\{[0-9A-Fa-f\-]{36}\}", RegexOptions.Compiled);

    /// <summary>Командата за деинсталиране: (файл, аргументи) или null, ако няма.</summary>
    public static (string File, string Args)? Command(InstalledProgram p)
    {
        var u = p.UninstallString.Trim();
        // MSI: винаги „msiexec /x {код}“ (UninstallString понякога е „/I{код}“ – това е „промени“, не „махни“).
        if (p.IsMsi || u.StartsWith("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            var m = Guid.Match(u);
            var code = m.Success ? m.Value : Guid.Match(p.Id).Value;
            if (code.Length > 0) return ("msiexec.exe", $"/x {code}");
        }
        if (u.Length == 0) return null;
        return Split(u);
    }

    /// <summary>„"C:\a b\un.exe" /x“ или без кавички „C:\a b\un.exe /x“ → (файл, аргументи).</summary>
    public static (string File, string Args) Split(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd[1..end], cmd[(end + 1)..].Trim());
        }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return (cmd[..(exe + 4)], cmd[(exe + 4)..].Trim());
        int sp = cmd.IndexOf(' ');
        return sp > 0 ? (cmd[..sp], cmd[(sp + 1)..].Trim()) : (cmd, "");
    }

    /// <summary>Пуска деинсталатора и чака (той и пуснатите от него). „done“ = бутонът „Деинсталаторът приключи“.</summary>
    public static async Task<UninstallerOutcome> RunAsync(InstalledProgram p, CancellationToken done) =>
        (await RunExAsync(p, done, silent: false)).Outcome;

    /// <summary>
    /// Като <see cref="RunAsync"/>, но по избор тихо (без прозорци, ако деинсталаторът го може – <see cref="SilentUninstall"/>)
    /// и с още сведения: тихо ли е пуснат и иска ли рестарт (MSI 3010/1641).
    /// </summary>
    public static async Task<UninstallRun> RunExAsync(InstalledProgram p, CancellationToken done, bool silent)
    {
        if (p.IsStore) return new UninstallRun(await RemoveStoreAsync(p), Silent: true, Reboot: false);
        var quiet = silent ? SilentUninstall.Command(p) : null;
        var c = quiet ?? Command(p);
        if (c == null) return new UninstallRun(UninstallerOutcome.NoUninstaller, false, false);
        var (file, args) = c.Value;
        if (file.Contains('\\') && !File.Exists(Environment.ExpandEnvironmentVariables(file)))
            return new UninstallRun(UninstallerOutcome.NoUninstaller, false, false);

        Process proc;
        try
        {
            proc = Process.Start(new ProcessStartInfo(Environment.ExpandEnvironmentVariables(file), args)
                       { UseShellExecute = true, WindowStyle = quiet != null ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal })
                   ?? throw new InvalidOperationException();
        }
        catch (Exception) { return new UninstallRun(UninstallerOutcome.StartFailed, quiet != null, false); }

        await Task.Run(() => WaitTree(proc.Id, done));
        int code = 0;
        try { if (proc.HasExited) code = proc.ExitCode; } catch { }
        await Task.Delay(1000);
        var outcome = IsInstalled(p) ? UninstallerOutcome.StillInstalled : UninstallerOutcome.Removed;
        return new UninstallRun(outcome, quiet != null, SilentUninstall.IsRebootCode(code));
    }

    /// <summary>Чака процеса и всичките му наследници (по родителски PID), докато не остане нито един.</summary>
    private static void WaitTree(int rootPid, CancellationToken done)
    {
        var tracked = new HashSet<int> { rootPid };
        int quietRounds = 0;
        while (!done.IsCancellationRequested)
        {
            var snap = Snapshot();
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var (pid, parent) in snap)
                    if (tracked.Contains(parent) && tracked.Add(pid)) grew = true;
            }
            var alive = snap.Select(s => s.Pid).ToHashSet();
            bool anyAlive = tracked.Any(alive.Contains);
            // Родителските PID остават в tracked, за да хванем и децата на вече приключили процеси.
            quietRounds = anyAlive ? 0 : quietRounds + 1;
            if (quietRounds >= 6) return; // ~2 сек без нито един жив
            Thread.Sleep(330);
        }
    }

    private static List<(int Pid, int Parent)> Snapshot()
    {
        var res = new List<(int, int)>();
        IntPtr h = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (h == IntPtr.Zero || h == new IntPtr(-1)) return res;
        try
        {
            var e = new PROCESSENTRY32 { dwSize = Marshal.SizeOf<PROCESSENTRY32>() };
            for (bool ok = Process32FirstW(h, ref e); ok; ok = Process32NextW(h, ref e))
                res.Add((e.th32ProcessID, e.th32ParentProcessID));
        }
        finally { CloseHandle(h); }
        return res;
    }

    private static async Task<UninstallerOutcome> RemoveStoreAsync(InstalledProgram p)
    {
        try
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            var r = await pm.RemovePackageAsync(p.PackageFullName);
            return r.IsRegistered ? UninstallerOutcome.StillInstalled : (IsInstalled(p) ? UninstallerOutcome.StillInstalled : UninstallerOutcome.Removed);
        }
        catch (Exception) { return IsInstalled(p) ? UninstallerOutcome.StillInstalled : UninstallerOutcome.Removed; }
    }

    /// <summary>Още ли е в списъка на Windows (ключът в Uninstall или Store пакетът).</summary>
    public static bool IsInstalled(InstalledProgram p)
    {
        if (p.IsStore)
        {
            try { return new Windows.Management.Deployment.PackageManager().FindPackagesForUser(string.Empty, p.PackageFamilyName).Any(); }
            catch { return false; }
        }
        var (hive, view, key) = UninstallKey(p);
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var k = root.OpenSubKey(key);
        return k != null;
    }

    /// <summary>Къде е записът на програмата в регистъра.</summary>
    public static (RegistryHive Hive, RegistryView View, string Path) UninstallKey(InstalledProgram p)
    {
        var name = p.Id[(p.Id.IndexOf(':') + 1)..];
        return p.Source switch
        {
            ProgramSource.Machine32 => (RegistryHive.LocalMachine, RegistryView.Registry32, $@"{InstalledPrograms.UninstallPath}\{name}"),
            ProgramSource.User => (RegistryHive.CurrentUser, RegistryView.Registry64, $@"{InstalledPrograms.UninstallPath}\{name}"),
            _ => (RegistryHive.LocalMachine, RegistryView.Registry64, $@"{InstalledPrograms.UninstallPath}\{name}"),
        };
    }

    /// <summary>Затваря нормално (като с X) програмите, пуснати от папката; връща колко още работят.</summary>
    public static int CloseRunning(string installDir, bool force)
    {
        installDir = installDir.TrimEnd('\\');
        if (installDir.Length <= 3) return 0;
        int left = 0;
        foreach (var pr in Process.GetProcesses())
        {
            try
            {
                var f = pr.MainModule?.FileName;
                if (f == null || !f.StartsWith(installDir + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                if (force) { pr.Kill(true); pr.WaitForExit(5000); continue; }
                pr.CloseMainWindow();
                if (!pr.WaitForExit(8000)) left++;
            }
            catch { }
            finally { pr.Dispose(); }
        }
        return left;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public int dwSize; public int cntUsage; public int th32ProcessID; public IntPtr th32DefaultHeapID; public int th32ModuleID;
        public int cntThreads; public int th32ParentProcessID; public int pcPriClassBase; public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr h, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr h, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
