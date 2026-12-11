using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace MaxaWipe.Cleanup;

/// <summary>
/// „Последни“ на Windows и Office: .lnk файлове в %APPDATA%\Microsoft\Windows\Recent и
/// %APPDATA%\Microsoft\Office\Recent, които сочат към контейнера. Заедно с всеки .lnk се маха
/// и записът му в Explorer\RecentDocs (там е само името на .lnk файла).
/// </summary>
public sealed class RecentLinksSource(IEnumerable<string>? folders = null, RegistryKey? userRoot = null,
    string recentDocsPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\RecentDocs") : ITraceSource
{
    private readonly RegistryKey _user = userRoot ?? Registry.CurrentUser;
    private readonly string[] _folders = (folders ??
    [
        Environment.GetFolderPath(Environment.SpecialFolder.Recent),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Office\Recent"),
    ]).ToArray();

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var items = new List<TraceItem>();
        var lnkNames = new List<string>();
        foreach (var folder in _folders.Where(Directory.Exists))
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*.lnk"))
            {
                string? target;
                bool approx;
                try { target = LnkTarget(File.ReadAllBytes(f), ctx, out approx); }
                catch (IOException) { continue; }
                if (target == null) continue;
                lnkNames.Add(Path.GetFileName(f));
                string file = f;
                items.Add(new TraceItem("„Последни“ файлове", folder, target, () => File.Delete(file)) { Recommended = !approx });
            }
        }

        // RecentDocs: стойности с името на някой от горните .lnk. MaxaWipe, режим „всичко“: всички стойности.
        if (lnkNames.Count > 0 || ctx.Mode == TraceMode.All)
        {
            var keys = new List<string> { recentDocsPath };
            using (var rd = _user.OpenSubKey(recentDocsPath))
                if (rd != null) keys.AddRange(rd.GetSubKeyNames().Select(s => $@"{recentDocsPath}\{s}"));
            foreach (var kp in keys)
            {
                using var k = _user.OpenSubKey(kp);
                if (k == null) continue;
                foreach (var n in k.GetValueNames().Where(n => uint.TryParse(n, out _)))
                {
                    if (k.GetValue(n) is not byte[] d) continue;
                    var lnk = ctx.Mode == TraceMode.All
                        ? FirstUnicodeString(d)
                        : lnkNames.FirstOrDefault(l => RegistryTools.ContainsUnicode(d, l));
                    if (lnk == null) continue;
                    string keyPath = kp, name = n;
                    items.Add(new TraceItem("Explorer – RecentDocs", @"HKCU\" + keyPath, lnk,
                        () => RegistryTools.RemoveMruValue(_user, keyPath, name)));
                }
            }
        }
        return items;
    }

    /// <summary>Първото име в запис на RecentDocs (за показване).</summary>
    private static string FirstUnicodeString(byte[] d)
    {
        var s = ReadUnicodeZ(d, 0);
        return s.Length > 0 ? s : "(запис)";
    }

    /// <summary>
    /// Пътят, към който сочи .lnk (LinkInfo → LocalBasePath), ако е от търсеното; иначе null.
    /// Ако LinkInfo липсва, гледа shell item на диска в IDList (в режим „по папка“ – приблизително).
    /// MaxaWipe, режим „всичко“: всеки .lnk.
    /// </summary>
    internal static string? LnkTarget(byte[] b, TraceContext ctx, out bool approximate)
    {
        approximate = false;
        if (b.Length < 0x4C || BitConverter.ToUInt32(b, 0) != 0x4C)
            return ctx.Mode == TraceMode.All ? "(неразпознат .lnk)" : null;
        if (ctx.Mode == TraceMode.All) return LocalPath(b) ?? "(папка, мрежа или приложение)";
        string? local = LocalPath(b);
        if (local != null) return ctx.MatchesPath(local) ? local : null;
        if (ctx.Mode == TraceMode.Folders)
        {
            approximate = true;
            return RegistryTools.ContainsFolderNames(b, ctx) ? "(вероятно папка или файл от избраната папка)" : null;
        }
        return RegistryTools.ContainsDriveItem(b, ctx) ? "(папка или файл на контейнера)" : null;
    }

    /// <summary>LinkInfo → LocalBasePath (Unicode или ANSI) или null, ако няма. (MaxaWipe: ползва се и за преките пътища.)</summary>
    internal static string? LocalPath(byte[] b)
    {
        uint flags = BitConverter.ToUInt32(b, 0x14);
        int pos = 0x4C;
        if ((flags & 0x1) != 0) pos += 2 + BitConverter.ToUInt16(b, pos); // LinkTargetIDList
        if ((flags & 0x2) != 0 && pos + 0x1C <= b.Length)                  // LinkInfo
        {
            int li = pos;
            uint headerSize = BitConverter.ToUInt32(b, li + 4);
            uint liFlags = BitConverter.ToUInt32(b, li + 8);
            if ((liFlags & 0x1) != 0)
            {
                string? path = null;
                if (headerSize >= 0x24)
                {
                    int uoff = (int)BitConverter.ToUInt32(b, li + 0x1C);
                    if (uoff > 0) path = ReadUnicodeZ(b, li + uoff);
                }
                if (string.IsNullOrEmpty(path))
                    path = ReadAnsiZ(b, li + (int)BitConverter.ToUInt32(b, li + 0x10));
                return string.IsNullOrEmpty(path) ? null : path;
            }
        }
        return null;
    }

    private static string ReadAnsiZ(byte[] b, int at)
    {
        int end = at;
        while (end < b.Length && b[end] != 0) end++;
        return Encoding.Default.GetString(b, at, end - at);
    }

    private static string ReadUnicodeZ(byte[] b, int at)
    {
        int end = at;
        while (end + 1 < b.Length && (b[end] != 0 || b[end + 1] != 0)) end += 2;
        return Encoding.Unicode.GetString(b, at, end - at);
    }
}

/// <summary>
/// Jump Lists (списъците при десен бутон върху програма в лентата и „Бърз достъп“ на Explorer).
/// За познатите програми записите се махат поотделно през функциите на Windows
/// (IApplicationDocumentLists / IApplicationDestinations) – останалите файлове остават.
/// Списъци на непознати програми, които съдържат контейнера, само се показват.
/// </summary>
public sealed class JumpListSource(IEnumerable<string>? appIds = null, string? automaticDestinationsFolder = null) : ITraceSource
{
    public static readonly string[] KnownAppIds =
    [
        "Microsoft.Windows.Explorer",
        "Microsoft.Office.EXCEL.EXE.15", "Microsoft.Office.WINWORD.EXE.15", "Microsoft.Office.POWERPNT.EXE.15",
        "Microsoft.Office.MSACCESS.EXE.15", "Microsoft.Office.ONENOTE.EXE.15", "Microsoft.Office.OUTLOOK.EXE.15",
        @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\notepad.exe",
        @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\mspaint.exe",
        @"{6D809377-6AF0-444B-8957-A3773F02200E}\Windows NT\Accessories\wordpad.exe",
    ];

    private readonly string[] _appIds = (appIds ?? KnownAppIds).ToArray();
    private readonly string _autoDest = automaticDestinationsFolder ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Recent\AutomaticDestinations");

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var items = new List<TraceItem>();
        foreach (var appId in _appIds)
        {
            foreach (var (path, _) in JumpListNative.List(appId))
            {
                if (!ctx.IsContainerPath(path)) continue;
                // MaxaWipe: стандартните папки, закачени в „Бърз достъп“ на Explorer, не се махат (открито в Sandbox).
                if (appId == "Microsoft.Windows.Explorer" && DefaultPinned.Contains(path.TrimEnd('\\'))) continue;
                string id = appId, p = path;
                items.Add(new TraceItem("Jump List", ShortAppName(id), p, () => JumpListNative.Remove(id, p)));
            }
        }

        // Други програми: файлът съдържа пътя, но програмата не е позната – само за сведение.
        if (Directory.Exists(_autoDest))
        {
            foreach (var f in Directory.EnumerateFiles(_autoDest, "*.automaticDestinations-ms"))
            {
                // MaxaWipe, режим „всичко“: целият файл на списъка се трие (Windows го прави наново),
                // но без отметка – в него са и закачените (pinned) елементи.
                if (ctx.Mode == TraceMode.All)
                {
                    string file = f;
                    items.Add(new TraceItem("Jump List – целият списък (и закачените)", _autoDest, Path.GetFileName(f),
                        () => File.Delete(file)) { Recommended = false });
                    continue;
                }
                byte[] d;
                try { d = File.ReadAllBytes(f); } catch (IOException) { continue; }
                if (!RegistryTools.ContainsUnicodePath(d, ctx)) continue;
                items.Add(new TraceItem("Jump List – файл, който съдържа контейнера", _autoDest, Path.GetFileName(f),
                    () => { }) { ReportOnly = true });
            }
        }
        return items;
    }

    /// <summary>Папките, които Windows закача в „Бърз достъп“ по подразбиране.</summary>
    internal static readonly HashSet<string> DefaultPinned = new(new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
    }.Where(p => p.Length > 0).Select(p => p.TrimEnd('\\')), StringComparer.OrdinalIgnoreCase);

    private static string ShortAppName(string appId) =>
        appId.Contains('\\') ? Path.GetFileName(appId) : appId.Replace("Microsoft.Office.", "").Replace(".EXE.15", "");
}

/// <summary>
/// Prefetch (C:\Windows\Prefetch\*.pf): Windows помни кои файлове е чела всяка програма при пускане.
/// Махат се .pf файловете, в които се споменава томът на контейнера („\DEVICE\VERACRYPTVOLUMEX“).
/// Prefetch е само ускорител – Windows си го създава отново. Иска админ права.
/// </summary>
public sealed class PrefetchSource(string? folder = null) : ITraceSource
{
    private readonly string _folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var items = new List<TraceItem>();
        if (!Directory.Exists(_folder)) return items;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(_folder, "*.pf").ToList(); }
        catch (UnauthorizedAccessException) { return items; }

        // MaxaWipe, режим „всичко“: всички .pf – без отметка (само забавят малко следващото пускане на програмите).
        if (ctx.Mode == TraceMode.All)
        {
            foreach (var f in files)
            {
                string file = f;
                items.Add(new TraceItem("Prefetch", _folder, Path.GetFileName(f), () => File.Delete(file)) { Recommended = false });
            }
            return items;
        }

        var (exact, approx) = Needles(ctx);
        foreach (var f in files)
        {
            byte[] data;
            try { data = Prefetch.ReadDecompressed(f); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { continue; }
            bool isExact = exact.Any(n => data.AsSpan().IndexOf(n) >= 0);
            if (!isExact && !approx.Any(n => data.AsSpan().IndexOf(n) >= 0)) continue;
            string file = f;
            items.Add(new TraceItem("Prefetch", _folder, Path.GetFileName(f), () => File.Delete(file)) { Recommended = isExact });
        }
        return items;
    }

    /// <summary>
    /// Какво се търси в .pf. Контейнери: „\VERACRYPTVOLUMEX“ + серийните номера; дискове: серийните номера;
    /// папки: „-сериен}\ПАПКА\“ (точно), а ако дискът не е свързан – „}\ПАПКА\“ на всеки том (приблизително).
    /// Prefetch пише пътищата с главни букви.
    /// </summary>
    private static (List<byte[]> Exact, List<byte[]> Approx) Needles(TraceContext ctx)
    {
        var exact = new List<byte[]>();
        var approx = new List<byte[]>();
        if (ctx.Mode == TraceMode.Containers)
            exact.AddRange(ctx.Letters.Select(l => Encoding.Unicode.GetBytes(@"\VERACRYPTVOLUME" + l)));
        if (ctx.Mode is TraceMode.Containers or TraceMode.Drives)
            exact.AddRange(ctx.VolumeSerials.Select(s => Encoding.Unicode.GetBytes($"-{s:x8}}}")));
        if (ctx.Mode == TraceMode.Folders)
            foreach (var f in ctx.Folders)
            {
                var rest = f[2..].TrimEnd('\\').ToUpperInvariant() + "\\";
                if (rest == "\\") rest = "";
                var serial = TraceContext.SerialOf(f[0]);
                if (serial != null) exact.Add(Encoding.Unicode.GetBytes($"-{serial.Value:x8}}}{rest}"));
                else if (rest.Length > 0) approx.Add(Encoding.Unicode.GetBytes("}" + rest));
            }
        return (exact, approx);
    }
}

internal static class Prefetch
{
    /// <summary>Windows 10 пази .pf компресирани (подпис „MAM\x04“, Xpress Huffman).</summary>
    public static byte[] ReadDecompressed(string path)
    {
        var b = File.ReadAllBytes(path);
        if (b.Length < 8 || b[0] != 'M' || b[1] != 'A' || b[2] != 'M') return b;
        uint size = BitConverter.ToUInt32(b, 4);
        if (size > 64 * 1024 * 1024) throw new InvalidDataException();
        var outBuf = new byte[size];
        const ushort XpressHuff = 4;
        if (RtlGetCompressionWorkSpaceSize(XpressHuff, out uint ws, out _) != 0) throw new InvalidDataException();
        var work = new byte[ws];
        int st = RtlDecompressBufferEx(XpressHuff, outBuf, (uint)outBuf.Length, b.AsSpan(8).ToArray(), (uint)(b.Length - 8), out uint final, work);
        if (st != 0) throw new InvalidDataException();
        return outBuf.AsSpan(0, (int)final).ToArray();
    }

    [DllImport("ntdll.dll")]
    private static extern int RtlGetCompressionWorkSpaceSize(ushort format, out uint bufferWorkSpaceSize, out uint fragmentWorkSpaceSize);

    [DllImport("ntdll.dll")]
    private static extern int RtlDecompressBufferEx(ushort format, byte[] uncompressed, uint uncompressedSize,
        byte[] compressed, uint compressedSize, out uint finalUncompressedSize, byte[] workSpace);
}
