using System.ComponentModel;
using System.Globalization;
using MaxaWipe.App.Localization;
using MaxaWipe.Cleanup;

namespace MaxaWipe.App.General;

/// <summary>Вид следа в прегледа „на сухо“ (с отметка за всички елементи вътре).</summary>
public sealed class CategoryNode : INotifyPropertyChanged
{
    /// <param name="showCategory">Групата е програма (не вид) – тогава видът се пише в реда на всяка следа.</param>
    public CategoryNode(string raw, IEnumerable<TraceItem> items, bool showCategory = false)
    {
        Raw = raw;
        Items = items.Select(i => new ItemNode(i, this, showCategory)).ToList();
        Loc.Instance.PropertyChanged += (_, _) => Raise(nameof(Name), nameof(Help), nameof(Summary));
    }

    /// <summary>Името на вида, както го дава общият код (на български) – ключ за превода.</summary>
    public string Raw { get; }
    public List<ItemNode> Items { get; }

    public string Name => CategoryTexts.Name(Raw);
    public string Help => CategoryTexts.Help(Raw);
    /// <summary>Паролите (на Windows и на браузърите) – името е в червено, изтриването е необратимо.</summary>
    public bool IsDanger => Raw is CredentialsSource.Category or ProgramDataScanner.CategoryPasswords;
    public bool HasHelp => Help.Length > 0;
    public string Summary
    {
        get
        {
            long size = Items.Sum(i => i.Trace.Size);
            return size > 0
                ? Loc.Instance.Format("Gen_CountSize", Items.Count, Format.Size(size))
                : Loc.Instance.Format("Gen_Count", Items.Count);
        }
    }

    /// <summary>true – всички, false – нито един, null – част.</summary>
    public bool? IsChecked
    {
        get
        {
            int n = Items.Count(i => i.IsChecked);
            return n == 0 ? false : n == Items.Count ? true : null;
        }
        set
        {
            bool v = value ?? false;
            foreach (var i in Items) i.SetChecked(v, notifyParent: false);
            ChildChanged();
        }
    }

    private bool _expanded;
    public bool IsExpanded { get => _expanded; set { _expanded = value; Raise(nameof(IsExpanded)); } }

    internal void ChildChanged()
    {
        Raise(nameof(IsChecked));
        SelectionChanged?.Invoke();
    }

    /// <summary>Сменена е някоя отметка (за сбора долу).</summary>
    public event Action? SelectionChanged;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

/// <summary>Една следа в прегледа „на сухо“.</summary>
public sealed class ItemNode : INotifyPropertyChanged
{
    public ItemNode(TraceItem trace, CategoryNode parent, bool showCategory = false)
    {
        Trace = trace;
        _parent = parent;
        _showCategory = showCategory;
        _checked = trace.Recommended && !trace.ReportOnly;
    }

    private readonly CategoryNode _parent;
    private readonly bool _showCategory;
    public TraceItem Trace { get; }

    public string Text => Trace.Tag is CredentialInfo ci
        ? (ci.Critical ? "⚠ " : "") + ci.Target + (string.IsNullOrEmpty(ci.User) ? "" : "   (" + ci.User + ")")
        : Trace.Category == RecycleBinSource.Category
        ? Loc.Instance.Format("Gen_BinItems", Trace.Location, Trace.Detail)
        : _showCategory   // групата е програмата – видът е в реда
            ? CategoryTexts.Name(Trace.Category) + ": " + Trace.Detail
            : Trace.Detail;
    public string SizeText => Trace.Tag is CredentialInfo ci
        ? Loc.Instance["CredKind_" + ci.Kind switch
        {
            CredentialKind.Generic => "Generic",
            CredentialKind.DomainPassword => "Domain",
            CredentialKind.DomainCertificate or CredentialKind.GenericCertificate => "Cert",
            _ => "Other",
        }] + (ci.LastWritten > DateTime.MinValue ? "  ·  " + ci.LastWritten.ToString("d", Loc.Instance.Culture) : "")
        : Trace.Tag is UnknownCacheInfo uc   // стъпка 8: размер · къде (Local/Roaming …) · последна промяна
        ? Format.Size(Trace.Size) + "  ·  " + uc.Root + (uc.Newest > DateTime.MinValue ? "  ·  " + uc.Newest.ToString("d", Loc.Instance.Culture) : "")
        : Trace.Size > 0 ? Format.Size(Trace.Size) : "";
    public string Where => Trace.Tag is CredentialInfo { Critical: true } ? Loc.Instance["Cred_CriticalNote"] : Trace.Location;
    public bool CanCheck => !Trace.ReportOnly;
    /// <summary>Съмнителните (без отметка по подразбиране) са с по-блед текст. Паролите – с нормален (ръчен избор, не съмнение).</summary>
    public double Opacity => Trace.Recommended || Trace.Tag is CredentialInfo or UnknownCacheInfo ? 1.0 : 0.65;
    public bool IsCritical => Trace.Tag is CredentialInfo { Critical: true };

    // ---- Стъпка 9: „Никога не показвай това“ (десен бутон) ----

    /// <summary>Папката/файлът на следата (за изключенията) или null (напр. запис в регистъра).</summary>
    public string? ExcludePath => Exclusions.PathOf(Trace);
    public bool CanExclude => ExcludePath != null;

    private bool _hidden;
    public System.Windows.Visibility RowVisibility => _hidden ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    /// <summary>Скрива реда веднага и маха отметката (няма да се почисти).</summary>
    public void Hide()
    {
        SetChecked(false, notifyParent: true);
        _hidden = true;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowVisibility)));
    }

    private bool _checked;
    public bool IsChecked { get => _checked; set => SetChecked(value, notifyParent: true); }

    internal void SetChecked(bool v, bool notifyParent)
    {
        if (Trace.ReportOnly) v = false;
        if (_checked == v) return;
        _checked = v;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
        if (notifyParent) _parent.ChildChanged();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public static class Format
{
    public static string Size(long bytes)
    {
        var c = Loc.Instance.Culture;
        string[] u = c.TwoLetterISOLanguageName == "bg" ? ["Б", "КБ", "МБ", "ГБ"] : ["B", "KB", "MB", "GB"];
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return (i == 0 ? v.ToString("0", c) : v.ToString("0.#", c)) + " " + u[i];
    }
}

/// <summary>Превод на имената на видовете следи (общият код ги дава на български) и обясненията (?).</summary>
public static class CategoryTexts
{
    private static readonly Dictionary<string, string> Keys = new()
    {
        ["„Последни“ файлове"] = "Recent",
        ["Explorer – RecentDocs"] = "RecentDocs",
        ["Jump List"] = "JumpList",
        ["Jump List – целият списък (и закачените)"] = "JumpListFiles",
        ["Jump List – файл, който съдържа контейнера"] = "JumpListReport",
        ["Prefetch"] = "Prefetch",
        ["Explorer – адресна лента"] = "TypedPaths",
        ["Explorer – „Изпълни“"] = "RunMru",
        ["Диалози „Отвори/Запиши“"] = "Dialogs",
        ["Shellbags (разгледани папки)"] = "Shellbags",
        ["Mount Manager (букви на дискове)"] = "MountManager",
        ["Explorer – MountPoints2"] = "MountPoints2",
        [TempFilesSource.CategoryUser] = "TempUser",
        [TempFilesSource.CategoryWindows] = "TempWindows",
        [ThumbnailCacheSource.Category] = "Thumbs",
        [CrashReportsSource.Category] = "Crash",
        [RecycleBinSource.Category] = "Bin",
        [ProgramDataScanner.CategoryCache] = "ProgCache",
        [ProgramDataScanner.CategoryLogs] = "ProgLogs",
        [ProgramDataScanner.CategoryCrash] = "ProgCrash",
        [LeftoverFinder.CatFolders] = "LeftFolders",
        [LeftoverFinder.CatRegistry] = "LeftRegistry",
        [LeftoverFinder.CatAutostart] = "LeftAutostart",
        [LeftoverFinder.CatShortcuts] = "LeftShortcuts",
        [LeftoverFinder.CatShell] = "LeftShell",
        [LeftoverFinder.CatServices] = "LeftServices",
        [LeftoverFinder.CatTasks] = "LeftTasks",
        [LeftoverFinder.CatShared] = "LeftShared",
        [UsageTraceFinder.Category] = "Usage",
        [ProgramDataScanner.CategoryHistory] = "ProgHistory",
        [ProgramDataScanner.CategoryCookies] = "ProgCookies",
        [ProgramDataScanner.CategoryPasswords] = "ProgPasswords",
        [MaxaWipe.Cleanup.Known.KnownFinder.CategoryBrowserCache] = "BrowserCache",
        [MaxaWipe.Cleanup.Known.KnownFinder.CategoryWindowsApps] = "WindowsApps",
        [CredentialsSource.Category] = "WinCreds",
        [UnknownCacheSource.Category] = "Unknown",
    };

    /// <summary>Подредба в списъка: първо „Последни“ и Explorer, накрая файловете и кошчето.</summary>
    public static int Order(string raw)
    {
        var k = KeyOf(raw);
        int i = Array.IndexOf(
            ["Recent", "RecentDocs", "JumpList", "JumpListFiles", "Office", "Dialogs", "TypedPaths", "RunMru", "Shellbags",
             "WindowsApps", "Prefetch", "MountManager", "MountPoints2", "Thumbs", "BrowserCache", "TempUser", "TempWindows", "Crash", "Unknown", "Bin", "WinCreds"], k);
        return i < 0 ? 99 : i;
    }

    private static string KeyOf(string raw) =>
        raw.StartsWith("Office ") ? "Office" : Keys.TryGetValue(raw, out var k) ? k : "";

    public static string Name(string raw)
    {
        var k = KeyOf(raw);
        if (k == "") return raw;
        return k == "Office" ? Loc.Instance.Format("Cat_Office", raw["Office ".Length..]) : Loc.Instance["Cat_" + k];
    }

    public static string Help(string raw)
    {
        var k = KeyOf(raw);
        return k == "" ? "" : Loc.Instance["Help_" + k];
    }
}
