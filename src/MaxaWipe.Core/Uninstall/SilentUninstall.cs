using System.Text;
using System.Text.RegularExpressions;
using MaxaWipe.Core.Programs;

namespace MaxaWipe.Core.Uninstall;

/// <summary>
/// Тихо деинсталиране (без прозорци), където е възможно:
/// записана тиха команда (QuietUninstallString) → MSI (/qn) → Inno Setup (/VERYSILENT) → NSIS (/S).
/// Видът на деинсталатора се разпознава по САМИЯ файл (подпис вътре), не само по името. Иначе – null (нормално пускане).
/// </summary>
public static class SilentUninstall
{
    private static readonly Regex InnoName = new(@"^unins\d{3}\.exe$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static (string File, string Args)? Command(InstalledProgram p, Func<string, byte[]?>? readHead = null)
    {
        readHead ??= ReadHead;
        if (p.QuietUninstallString.Trim().Length > 0) return UninstallerRunner.Split(p.QuietUninstallString);
        var normal = UninstallerRunner.Command(p);
        if (normal == null) return null;
        var (file, args) = normal.Value;
        if (file.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
            return (file, args + " /qn /norestart");
        var head = readHead(Environment.ExpandEnvironmentVariables(file));
        if (head == null) return null;
        if (InnoName.IsMatch(Path.GetFileName(file)) && Contains(head, "Inno Setup"))
            return (file, Join(args, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART"));
        if (Contains(head, "Nullsoft") || Contains(head, "NullsoftInst"))
            return (file, Join(args, "/S"));
        return null;
    }

    private static string Join(string a, string b) => a.Length == 0 ? b : a + " " + b;

    private static bool Contains(byte[] data, string ascii) =>
        data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(ascii)) >= 0 || data.AsSpan().IndexOf(Encoding.Unicode.GetBytes(ascii)) >= 0;

    /// <summary>Първите 4 МБ от файла (подписите на Inno/NSIS са там).</summary>
    private static byte[]? ReadHead(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var fs = File.OpenRead(file);
            var buf = new byte[(int)Math.Min(fs.Length, 4 << 20)];
            int n = 0;
            while (n < buf.Length) { int r = fs.Read(buf, n, buf.Length - n); if (r <= 0) break; n += r; }
            return buf;
        }
        catch { return null; }
    }

    /// <summary>MSI кодове за „нужен е рестарт“ (3010 – по-късно; 1641 – започнат).</summary>
    public static bool IsRebootCode(int exitCode) => exitCode is 3010 or 1641;
}
