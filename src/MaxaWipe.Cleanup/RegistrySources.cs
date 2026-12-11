using System.Text;
using Microsoft.Win32;

namespace MaxaWipe.Cleanup;

/// <summary>
/// Office („Последни“ в Excel, Word, PowerPoint ...): HKCU\Software\Microsoft\Office\&lt;версия&gt;\&lt;програма&gt;\
/// File MRU / Place MRU и User MRU\*\File MRU / Place MRU. Стойности „Item N“ = „[F..][T..][O..]*X:\път“.
/// Махат се само записите към контейнера; останалите се преномерират, за да няма дупки.
/// </summary>
public sealed class OfficeMruSource(RegistryKey? root = null, string basePath = @"Software\Microsoft\Office") : ITraceSource
{
    private readonly RegistryKey _root = root ?? Registry.CurrentUser;

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        using var office = _root.OpenSubKey(basePath);
        if (office == null) yield break;
        foreach (var ver in office.GetSubKeyNames().Where(v => char.IsDigit(v[0])))
        {
            using var verKey = office.OpenSubKey(ver);
            if (verKey == null) continue;
            foreach (var app in verKey.GetSubKeyNames())
            {
                var appPath = $@"{basePath}\{ver}\{app}";
                var mruPaths = new List<string> { $@"{appPath}\File MRU", $@"{appPath}\Place MRU" };
                using (var userMru = _root.OpenSubKey($@"{appPath}\User MRU"))
                    if (userMru != null)
                        foreach (var id in userMru.GetSubKeyNames())
                        {
                            mruPaths.Add($@"{appPath}\User MRU\{id}\File MRU");
                            mruPaths.Add($@"{appPath}\User MRU\{id}\Place MRU");
                        }

                foreach (var mru in mruPaths)
                {
                    using var k = _root.OpenSubKey(mru);
                    if (k == null) continue;
                    foreach (var name in k.GetValueNames().Where(n => n.StartsWith("Item ") && !n.StartsWith("Item Metadata")))
                    {
                        var raw = k.GetValue(name) as string;
                        var path = ExtractPath(raw);
                        if (!ctx.IsContainerPath(path)) continue;
                        string keyPath = mru, value = raw!;
                        yield return new TraceItem($"Office {app}", $@"HKCU\{keyPath}", path!, () => RemoveAndCompact(keyPath, value));
                    }
                }
            }
        }
    }

    /// <summary>„[F00000000][T01DA...][O00000000]*C:\Docs\a.xlsx“ → „C:\Docs\a.xlsx“.</summary>
    public static string? ExtractPath(string? v)
    {
        if (v == null) return null;
        int star = v.IndexOf('*');
        return star >= 0 ? v[(star + 1)..] : v;
    }

    /// <summary>
    /// ПОПРАВЕНО в MaxaWipe (28.11.2026): записът се търси ПО СТОЙНОСТ, не по името „Item N“. Преди при
    /// две следи в един ключ преномерирането след първата разместваше имената и втората махаше чужд запис.
    /// </summary>
    private void RemoveAndCompact(string keyPath, string itemValue)
    {
        using var k = _root.OpenSubKey(keyPath, writable: true);
        if (k == null) return;
        var itemName = k.GetValueNames().FirstOrDefault(n =>
            n.StartsWith("Item ") && !n.StartsWith("Item Metadata") && k.GetValue(n) as string == itemValue);
        if (itemName == null) return;
        string num = itemName["Item ".Length..];
        k.DeleteValue(itemName, false);
        k.DeleteValue("Item Metadata " + num, false);

        // Преномериране: Item 1..n (+ Item Metadata) в същия ред.
        var items = k.GetValueNames()
            .Where(n => n.StartsWith("Item ") && !n.StartsWith("Item Metadata") && int.TryParse(n[5..], out _))
            .Select(n => (n: int.Parse(n[5..]), v: k.GetValue(n), meta: k.GetValue("Item Metadata " + n[5..])))
            .OrderBy(x => x.n).ToList();
        foreach (var it in items)
        {
            k.DeleteValue($"Item {it.n}", false);
            k.DeleteValue($"Item Metadata {it.n}", false);
        }
        for (int i = 0; i < items.Count; i++)
        {
            k.SetValue($"Item {i + 1}", items[i].v!);
            if (items[i].meta != null) k.SetValue($"Item Metadata {i + 1}", items[i].meta!);
        }
    }
}

/// <summary>
/// Explorer: адресната лента (TypedPaths) и „Изпълни“ (RunMRU).
/// </summary>
public sealed class ExplorerMruSource(RegistryKey? root = null,
    string explorerPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer") : ITraceSource
{
    private readonly RegistryKey _root = root ?? Registry.CurrentUser;

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var typed = $@"{explorerPath}\TypedPaths";
        using (var k = _root.OpenSubKey(typed))
            if (k != null)
                foreach (var n in k.GetValueNames())
                    if (n.StartsWith("url") && k.GetValue(n) is string s && ctx.IsContainerPath(s))
                    {
                        string value = s;
                        yield return new TraceItem("Explorer – адресна лента", $@"HKCU\{typed}", s, () => RemoveTyped(typed, value));
                    }

        var run = $@"{explorerPath}\RunMRU";
        using (var k = _root.OpenSubKey(run))
            if (k != null)
                foreach (var n in k.GetValueNames().Where(n => n.Length == 1))
                    if (k.GetValue(n) is string s && ctx.IsContainerPath(s))
                    {
                        string name = n;
                        yield return new TraceItem("Explorer – „Изпълни“", $@"HKCU\{run}", s.TrimEnd('1').TrimEnd('\\'),
                            () => RegistryTools.RemoveMruValue(_root, run, name));
                    }
    }

    /// <summary>ПОПРАВЕНО в MaxaWipe (28.11.2026): по стойност, не по „urlN“ (както при Office – преномерирането).</summary>
    private void RemoveTyped(string keyPath, string value)
    {
        using var k = _root.OpenSubKey(keyPath, writable: true);
        if (k == null) return;
        var name = k.GetValueNames().FirstOrDefault(n => n.StartsWith("url") && k.GetValue(n) as string == value);
        if (name == null) return;
        k.DeleteValue(name, false);
        var rest = k.GetValueNames().Where(n => n.StartsWith("url") && int.TryParse(n[3..], out _))
            .Select(n => (i: int.Parse(n[3..]), v: k.GetValue(n))).OrderBy(x => x.i).ToList();
        foreach (var r in rest) k.DeleteValue($"url{r.i}", false);
        for (int i = 0; i < rest.Count; i++) k.SetValue($"url{i + 1}", rest[i].v!);
    }
}

/// <summary>
/// Диалозите „Отвори/Запиши като“ на всички програми: ComDlg32\OpenSavePidlMRU (по разширения)
/// и LastVisitedPidlMRU (последна папка за всяка програма).
/// </summary>
public sealed class DialogMruSource(RegistryKey? root = null,
    string comDlgPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\ComDlg32") : ITraceSource
{
    private readonly RegistryKey _root = root ?? Registry.CurrentUser;

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var keys = new List<string> { $@"{comDlgPath}\LastVisitedPidlMRU", $@"{comDlgPath}\LastVisitedPidlMRULegacy" };
        using (var os = _root.OpenSubKey($@"{comDlgPath}\OpenSavePidlMRU"))
            if (os != null) keys.AddRange(os.GetSubKeyNames().Select(s => $@"{comDlgPath}\OpenSavePidlMRU\{s}"));

        foreach (var keyPath in keys)
        {
            using var k = _root.OpenSubKey(keyPath);
            if (k == null) continue;
            foreach (var n in k.GetValueNames().Where(n => uint.TryParse(n, out _)))
            {
                if (k.GetValue(n) is not byte[] data) continue;
                bool recommended = true;
                if (ctx.Mode == TraceMode.All) { }
                else if (ctx.Mode == TraceMode.Folders)
                {
                    // Пълен път в текста – сигурно; само имената на папките в PIDL – приблизително.
                    if (!RegistryTools.ContainsUnicodePath(data, ctx))
                    {
                        if (!RegistryTools.ContainsFolderNames(data, ctx)) continue;
                        recommended = false;
                    }
                }
                else if (!RegistryTools.ContainsDriveItem(data, ctx) && !RegistryTools.ContainsUnicodePath(data, ctx)) continue;
                string kp = keyPath, name = n;
                yield return new TraceItem("Диалози „Отвори/Запиши“", $@"HKCU\{kp}", $"запис {name}",
                    () => RegistryTools.RemoveMruValue(_root, kp, name)) { Recommended = recommended };
            }
        }
    }
}

/// <summary>
/// Shellbags – Explorer помни всяка разгледана папка (и на контейнера) в BagMRU.
/// Намира възела на диска на контейнера и маха целия му клон.
/// </summary>
public sealed class ShellbagsSource(RegistryKey? root = null, IEnumerable<string>? bagMruPaths = null) : ITraceSource
{
    private readonly RegistryKey _root = root ?? Registry.CurrentUser;
    private readonly string[] _paths = (bagMruPaths ??
    [
        @"Software\Microsoft\Windows\Shell\BagMRU",
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\BagMRU",
    ]).ToArray();

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var found = new List<TraceItem>();
        foreach (var p in _paths) Walk(p, ctx, found, depth: 0);
        return found;
    }

    private void Walk(string nodePath, TraceContext ctx, List<TraceItem> found, int depth)
    {
        if (depth > 3) return; // дисковете са близо до корена (Компютър → диск)
        using var node = _root.OpenSubKey(nodePath);
        if (node == null) return;
        foreach (var n in node.GetValueNames().Where(n => uint.TryParse(n, out _)))
        {
            if (node.GetValue(n) is not byte[] d) continue;
            if (IsDriveItem(d, ctx, out char letter))
            {
                if (ctx.Mode == TraceMode.Folders)
                {
                    // MaxaWipe: не целия диск, а само клона на папката – по имената на папките, ниво по ниво.
                    foreach (var f in ctx.Folders.Where(f => char.ToUpperInvariant(f[0]) == letter))
                    {
                        var parts = f[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length == 0) { found.Add(Branch(nodePath, n, $"{letter}:\\ и всички папки в него", false)); continue; }
                        if (node.GetSubKeyNames().Contains(n)) FindFolder($@"{nodePath}\{n}", parts, 0, f, found);
                    }
                    continue;
                }
                found.Add(Branch(nodePath, n, $"{letter}:\\ и всички папки в него", true));
            }
            else if (node.GetSubKeyNames().Contains(n))
            {
                Walk($@"{nodePath}\{n}", ctx, found, depth + 1);
            }
        }
    }

    private TraceItem Branch(string nodePath, string name, string detail, bool recommended) =>
        new("Shellbags (разгледани папки)", $@"HKCU\{nodePath}\{name}", detail, () =>
        {
            using (var w = _root.OpenSubKey(nodePath, writable: true)) w?.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
            RegistryTools.RemoveMruValue(_root, nodePath, name);
        }) { Recommended = recommended };

    /// <summary>
    /// MaxaWipe, режим „по папка“: търси под възела на диска поред имената от пътя (в shell item-а на всяка
    /// папка името е като UTF-16 текст, завършващ с нула). Намереният клон се маха – без отметка (по име).
    /// </summary>
    private void FindFolder(string nodePath, string[] parts, int level, string folder, List<TraceItem> found)
    {
        using var node = _root.OpenSubKey(nodePath);
        if (node == null) return;
        var needle = parts[level] + "\0";
        foreach (var n in node.GetValueNames().Where(n => uint.TryParse(n, out _)))
        {
            if (node.GetValue(n) is not byte[] d) continue;
            var text = Encoding.Unicode.GetString(d, 0, d.Length & ~1);
            // Името трябва да е цяло (с нула след него), а нечетното отместване се хваща с втори опит.
            var text2 = d.Length > 1 ? Encoding.Unicode.GetString(d, 1, (d.Length - 1) & ~1) : "";
            if (!text.Contains(needle, StringComparison.OrdinalIgnoreCase) &&
                !text2.Contains(needle, StringComparison.OrdinalIgnoreCase)) continue;
            if (level == parts.Length - 1)
                found.Add(Branch(nodePath, n, $"{folder} и всички папки в нея", false));
            else if (node.GetSubKeyNames().Contains(n))
                FindFolder($@"{nodePath}\{n}", parts, level + 1, folder, found);
        }
    }

    /// <summary>Shell item на диск: [размер u16][0x2F]["X:\"].</summary>
    internal static bool IsDriveItem(byte[] d, TraceContext ctx, out char letter)
    {
        letter = '\0';
        if (d.Length < 6 || (d[2] & 0x70) != 0x20 || d[4] != ':' || d[5] != '\\') return false;
        letter = char.ToUpperInvariant((char)d[3]);
        return ctx.MatchesDrive(letter); // MaxaWipe: беше ctx.Letters.Contains(letter)
    }
}

/// <summary>
/// Mount Manager: HKLM\SYSTEM\MountedDevices – записи на драйвера на VeraCrypt („VeraCryptVolumeX“),
/// включително „призрачни“ букви; и HKCU\...\Explorer\MountPoints2\{GUID} на същите томове.
/// Записите на контейнерите, които са отворени В МОМЕНТА, не се пипат. Иска админ права.
/// </summary>
public sealed class MountPointsSource(RegistryKey? machineRoot = null, RegistryKey? userRoot = null,
    string mountedDevicesPath = @"SYSTEM\MountedDevices",
    string mountPoints2Path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2") : ITraceSource
{
    private readonly RegistryKey _machine = machineRoot ?? Registry.LocalMachine;
    private readonly RegistryKey _user = userRoot ?? Registry.CurrentUser;
    private const string Prefix = "VeraCryptVolume";

    /// <summary>
    /// Буквите, които драйверът на VeraCrypt някога е ползвал на този компютър (според MountedDevices).
    /// Нужни за ръчното „Покажи следите“ – там може да има следи и от минали сесии.
    /// </summary>
    public static HashSet<char> LettersEverUsed(RegistryKey? machineRoot = null, string mountedDevicesPath = @"SYSTEM\MountedDevices")
    {
        var res = new HashSet<char>();
        try
        {
            using var md = (machineRoot ?? Registry.LocalMachine).OpenSubKey(mountedDevicesPath);
            if (md == null) return res;
            foreach (var n in md.GetValueNames())
                if (md.GetValue(n) is byte[] d && d.Length == Prefix.Length + 1 && Encoding.ASCII.GetString(d).StartsWith(Prefix))
                {
                    res.Add((char)d[^1]);
                    if (n.StartsWith(@"\DosDevices\") && n.Length >= 13) res.Add(char.ToUpperInvariant(n[12]));
                }
        }
        catch (System.Security.SecurityException) { }
        return res;
    }

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var items = new List<TraceItem>();
        // MaxaWipe: засега само следите на VeraCrypt/MaxaVault (режими „контейнери“ и „всичко“).
        // Буквите на USB флашки и други дискове – по-рисково, ще се предложи отделно.
        if (ctx.Mode is TraceMode.Drives or TraceMode.Folders) return items;
        var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var md = _machine.OpenSubKey(mountedDevicesPath))
        {
            if (md == null) return items;
            foreach (var n in md.GetValueNames())
            {
                if (md.GetValue(n) is not byte[] d || d.Length != Prefix.Length + 1) continue;
                var s = Encoding.ASCII.GetString(d);
                if (!s.StartsWith(Prefix)) continue;
                char driverLetter = s[^1];
                if (ctx.MountedNow.Contains(driverLetter)) continue;
                if (n.StartsWith(@"\DosDevices\") && n.Length >= 13 && ctx.MountedNow.Contains(char.ToUpperInvariant(n[12]))) continue;

                int b = n.IndexOf('{'), e = n.IndexOf('}');
                if (b >= 0 && e > b) guids.Add(n[b..(e + 1)]);
                string name = n;
                items.Add(new TraceItem("Mount Manager (букви на дискове)", @"HKLM\" + mountedDevicesPath, $"{name} = {s}", () =>
                {
                    using var w = _machine.OpenSubKey(mountedDevicesPath, writable: true);
                    w?.DeleteValue(name, false);
                }));
            }
        }

        using (var mp = _user.OpenSubKey(mountPoints2Path))
            if (mp != null)
                foreach (var sub in mp.GetSubKeyNames().Where(guids.Contains))
                {
                    string s = sub;
                    items.Add(new TraceItem("Explorer – MountPoints2", @"HKCU\" + mountPoints2Path, s, () =>
                    {
                        using var w = _user.OpenSubKey(mountPoints2Path, writable: true);
                        w?.DeleteSubKeyTree(s, false);
                    }));
                }
        return items;
    }
}
