using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MaxaWipe.App.General;
using MaxaWipe.App.Localization;
using MaxaWipe.Cleanup;
using MaxaWipe.Core.Programs;

namespace MaxaWipe.App.ProgramsView;

/// <summary>Ред в списъка с програми. Размерът, иконата и „може да се почисти“ се допълват във фонов поток.</summary>
public sealed class ProgramRow : INotifyPropertyChanged
{
    public ProgramRow(InstalledProgram p)
    {
        Program = p;
        _size = p.EstimatedSize;
        Loc.Instance.PropertyChanged += (_, _) => Raise(nameof(SizeText), nameof(CleanableText), nameof(SourceText),
            nameof(CacheText), nameof(LogsText), nameof(CrashText), nameof(RunningText));
    }

    public InstalledProgram Program { get; }
    public string Name => Program.Name;
    public string Publisher => Program.Publisher;
    public string Version => Program.Version;
    public string SourceText => Program.IsStore ? "Store" : "";

    private bool _checked;
    public bool IsChecked { get => _checked; set { _checked = value; Raise(nameof(IsChecked)); CheckedChanged?.Invoke(); } }
    public event Action? CheckedChanged;

    private ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set { _icon = value; Raise(nameof(Icon)); } }

    private long? _size;
    /// <summary>За подредбата по размер (неизвестен = -1).</summary>
    public long SizeSort => _size ?? -1;
    public string SizeText => _size is long s && s > 0 ? Format.Size(s) : "";
    public void SetSize(long? s) { _size = s; Raise(nameof(SizeText), nameof(SizeSort)); }

    private bool _running;
    public bool IsRunning { get => _running; set { _running = value; Raise(nameof(IsRunning), nameof(RunningText)); } }
    public string RunningText => _running ? Loc.Instance["Prog_Running"] : "";

    // ---- Какво може да се почисти ----

    private List<(TraceItem Item, ProgramDataKind Kind)>? _items;
    public bool Scanned => _items != null;
    public IReadOnlyList<(TraceItem Item, ProgramDataKind Kind)> Items => _items ?? [];

    public void SetItems(List<(TraceItem Item, ProgramDataKind Kind)> items)
    {
        // Общото правило и познатата база често намират една и съща папка (напр. Cache) – веднъж.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _items = items.Where(x => seen.Add(x.Item.Detail)).ToList();
        Raise(nameof(CleanableText), nameof(CleanableSort), nameof(CacheText), nameof(LogsText), nameof(CrashText),
            nameof(HasCache), nameof(HasLogs), nameof(HasCrash), nameof(Scanned),
            nameof(HistoryText), nameof(CookiesText), nameof(PasswordsText), nameof(HasHistory), nameof(HasCookies), nameof(HasPasswords));
    }

    /// <summary>Програмата е в познатата база (история, бисквитки, пароли – стъпка 6).</summary>
    private bool _known;
    public bool IsKnown { get => _known; set { _known = value; Raise(nameof(IsKnown), nameof(NotKnown)); } }
    public bool NotKnown => !_known;
    /// <summary>Бележка от базата (напр. „Разговорите на Viber не се предлагат“).</summary>
    public string KnownNote { get; set; } = "";

    private long Bytes(ProgramDataKind k) => Items.Where(i => i.Kind == k).Sum(i => i.Item.Size);
    private int Count(ProgramDataKind k) => Items.Count(i => i.Kind == k);

    public long CleanableSort => _items == null ? -1 : Items.Sum(i => i.Item.Size);

    /// <summary>„кеш 120 МБ, логове 3 МБ“.</summary>
    public string CleanableText
    {
        get
        {
            if (_items == null) return "…";
            var parts = new List<string>();
            foreach (var (k, key) in new[] { (ProgramDataKind.Cache, "Prog_ShortCache"), (ProgramDataKind.History, "Prog_ShortHistory"),
                         (ProgramDataKind.Cookies, "Prog_ShortCookies"), (ProgramDataKind.Passwords, "Prog_ShortPasswords"),
                         (ProgramDataKind.Logs, "Prog_ShortLogs"), (ProgramDataKind.Crash, "Prog_ShortCrash") })
                if (Count(k) > 0) parts.Add(Loc.Instance[key] + " " + Format.Size(Bytes(k)));
            return string.Join(", ", parts);
        }
    }

    public bool HasCache => Count(ProgramDataKind.Cache) > 0;
    public bool HasLogs => Count(ProgramDataKind.Logs) > 0;
    public bool HasCrash => Count(ProgramDataKind.Crash) > 0;
    public string CacheText => Detail(ProgramDataKind.Cache);
    public string LogsText => Detail(ProgramDataKind.Logs);
    public string CrashText => Detail(ProgramDataKind.Crash);
    public bool HasHistory => Count(ProgramDataKind.History) > 0;
    public bool HasCookies => Count(ProgramDataKind.Cookies) > 0;
    public bool HasPasswords => Count(ProgramDataKind.Passwords) > 0;
    public string HistoryText => Detail(ProgramDataKind.History);
    public string CookiesText => Detail(ProgramDataKind.Cookies);
    public string PasswordsText => Detail(ProgramDataKind.Passwords);
    private string Detail(ProgramDataKind k) => Count(k) == 0 ? Loc.Instance["Prog_None"] : Loc.Instance.Format("Gen_CountSize", Count(k), Format.Size(Bytes(k)));

    // Отметките по категории (по подразбиране – всички налични).
    // По концепцията: кеш ☑, история ☑, логове ☑, сривове ☑, бисквитки ☐, пароли ☐ (червено предупреждение).
    private bool _cCache = true, _cLogs = true, _cCrash = true, _cHistory = true, _cCookies, _cPasswords;
    public bool CleanCache { get => _cCache; set { _cCache = value; CheckedChanged?.Invoke(); } }
    public bool CleanLogs { get => _cLogs; set { _cLogs = value; CheckedChanged?.Invoke(); } }
    public bool CleanCrash { get => _cCrash; set { _cCrash = value; CheckedChanged?.Invoke(); } }
    public bool CleanHistory { get => _cHistory; set { _cHistory = value; CheckedChanged?.Invoke(); } }
    public bool CleanCookies { get => _cCookies; set { _cCookies = value; CheckedChanged?.Invoke(); } }
    public bool CleanPasswords { get => _cPasswords; set { _cPasswords = value; CheckedChanged?.Invoke(); } }

    /// <summary>Следите за почистване според отметките по категории.</summary>
    public IEnumerable<TraceItem> SelectedTraces() => Items
        .Where(i => i.Kind switch
        {
            ProgramDataKind.Cache => CleanCache, ProgramDataKind.Logs => CleanLogs, ProgramDataKind.History => CleanHistory,
            ProgramDataKind.Cookies => CleanCookies, ProgramDataKind.Passwords => CleanPasswords, _ => CleanCrash,
        })
        .Select(i => i.Item);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

/// <summary>Иконите на програмите: DisplayIcon („път,индекс“) или логото на Store приложението.</summary>
public static class ProgramIcons
{
    /// <summary>Готова (замразена) картинка – може да се създаде във фонов поток.</summary>
    public static ImageSource? Load(InstalledProgram p)
    {
        try { return p.IsStore ? StoreLogo(p.Icon) : FromDisplayIcon(p.Icon); }
        catch { return null; }
    }

    private static ImageSource? FromDisplayIcon(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        spec = spec.Trim().Trim('"');
        int index = 0;
        int comma = spec.LastIndexOf(',');
        if (comma > 0 && int.TryParse(spec[(comma + 1)..].Trim(), out int i)) { index = i; spec = spec[..comma].Trim().Trim('"'); }
        spec = Environment.ExpandEnvironmentVariables(spec);
        if (!File.Exists(spec)) return null;
        if (spec.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return Bitmap(spec);
        var large = new IntPtr[1];
        if (ExtractIconEx(spec, index, large, null, 1) == 0 || large[0] == IntPtr.Zero) return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(large[0], Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
            src.Freeze();
            return src;
        }
        finally { DestroyIcon(large[0]); }
    }

    /// <summary>Логото на Store често е записано без мащаба (Logo.png), а на диска е Logo.scale-100.png.</summary>
    private static ImageSource? StoreLogo(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (File.Exists(path)) return Bitmap(path);
        var dir = Path.GetDirectoryName(path);
        if (dir == null || !Directory.Exists(dir)) return null;
        var name = Path.GetFileNameWithoutExtension(path);
        var f = Directory.EnumerateFiles(dir, name + ".*" + Path.GetExtension(path))
            .OrderBy(x => x.Contains("scale-100") ? 0 : x.Contains("targetsize-32") ? 1 : 2).FirstOrDefault();
        return f == null ? null : Bitmap(f);
    }

    private static ImageSource Bitmap(string file)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.UriSource = new Uri(file);
        b.DecodePixelWidth = 32;
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.EndInit();
        b.Freeze();
        return b;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr h);
}
