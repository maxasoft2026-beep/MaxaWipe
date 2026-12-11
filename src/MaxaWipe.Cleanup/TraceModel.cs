namespace MaxaWipe.Cleanup;

/// <summary>Една намерена следа: къде е, какво е и как се маха.</summary>
public sealed class TraceItem(string category, string location, string detail, Action remove)
{
    /// <summary>Вид следа (за списъка „на сухо“), напр. „Office – последни файлове“.</summary>
    public string Category { get; } = category;
    /// <summary>Къде е: ключ в регистъра или файл.</summary>
    public string Location { get; } = location;
    /// <summary>Какво точно ще се махне (име/път).</summary>
    public string Detail { get; } = detail;
    internal Action Remove { get; } = remove;

    /// <summary>Само за сведение – не се маха автоматично (напр. Jump List на непозната програма).</summary>
    public bool ReportOnly { get; init; }

    /// <summary>
    /// MaxaWipe: сигурна следа (true) – в прегледа „на сухо“ е отметната по подразбиране.
    /// false = съмнителна (приблизително съвпадение или нещо, което потребителят може да иска да запази) –
    /// показва се без отметка. Execute маха и двата вида – изборът е на прегледа.
    /// </summary>
    public bool Recommended { get; init; } = true;

    /// <summary>MaxaWipe: размер в байтове (файлове/папки/кошче), 0 = не е известен или е запис в регистъра.</summary>
    public long Size { get; init; }

    /// <summary>MaxaWipe: допълнителни данни за показване (напр. <see cref="CredentialInfo"/> – без паролата).</summary>
    public object? Tag { get; init; }

    public override string ToString() => $"[{Category}] {Location} → {Detail}";
}

/// <summary>
/// MaxaWipe: файлът е зает и е маркиран за изтриване при следващото пускане на Windows –
/// не е грешка, а отложено махане (броим го отделно).
/// </summary>
public sealed class PendingRebootException(string path) : Exception($"При рестарт: {path}");

/// <summary>Какво търсим (MaxaWipe).</summary>
public enum TraceMode
{
    /// <summary>Буквите на контейнерите на MaxaVault/VeraCrypt – точно както в MaxaVault.</summary>
    Containers,
    /// <summary>Всички записи в списъците (общо почистване).</summary>
    All,
    /// <summary>Записи към избрани букви на дискове (напр. флашка E:).</summary>
    Drives,
    /// <summary>Записи към избрани папки и всичко под тях.</summary>
    Folders,
}

/// <summary>
/// Кои следи търсим. В MaxaVault беше само „буквите на контейнерите“; в MaxaWipe е филтър с режим.
/// По подразбиране (Mode = Containers) поведението е точно като в MaxaVault.
/// </summary>
public sealed class TraceContext
{
    public TraceMode Mode { get; init; } = TraceMode.Containers;

    /// <summary>Буквите (Containers и Drives), напр. X, T.</summary>
    public IReadOnlySet<char> Letters { get; init; } = new HashSet<char>();

    /// <summary>Папките (Folders), напр. „D:\Лични“. Сравнението е без значение на малки/главни букви.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    /// <summary>Буквите, които В МОМЕНТА са монтирани – записите на Mount Manager за тях не се пипат.</summary>
    public IReadOnlySet<char> MountedNow { get; init; } = new HashSet<char>();

    /// <summary>
    /// Серийните номера на томовете (взети, докато са свързани). Prefetch записва
    /// томовете като „\VOLUME{време-сериен}“, а не с буквата.
    /// </summary>
    public IReadOnlySet<uint> VolumeSerials { get; init; } = new HashSet<uint>();

    /// <summary>
    /// MaxaWipe: сигурно изтриване (презаписване) на файловете при махане. Чете се В МОМЕНТА на
    /// почистването, затова може да се смени след прегледа „на сухо“ без ново търсене.
    /// </summary>
    public bool Secure { get; set; }

    // ---- Готови филтри ----

    public static TraceContext ForAll() => new() { Mode = TraceMode.All };

    /// <summary>Избрани дискове; серийните номера на свързаните се взимат веднага (за Prefetch).</summary>
    public static TraceContext ForDrives(IEnumerable<char> letters)
    {
        var set = letters.Select(char.ToUpperInvariant).ToHashSet();
        return new()
        {
            Mode = TraceMode.Drives,
            Letters = set,
            VolumeSerials = set.Select(SerialOf).Where(s => s != null).Select(s => s!.Value).ToHashSet(),
        };
    }

    public static TraceContext ForFolders(IEnumerable<string> folders) => new()
    {
        Mode = TraceMode.Folders,
        Folders = folders.Select(NormalizeFolder).Where(f => f.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
    };

    /// <summary>„d:/Лични/“ → „D:\Лични“.</summary>
    internal static string NormalizeFolder(string f)
    {
        f = f.Replace('/', '\\').Trim();
        if (f.Length >= 2 && f[1] == ':') f = char.ToUpperInvariant(f[0]) + f[1..];
        return f.Length > 3 ? f.TrimEnd('\\') : f;
    }

    // ---- Проверки (ползват ги източниците) ----

    /// <summary>Пътят е от търсеното (текстов път „X:\…“).</summary>
    public bool MatchesPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        switch (Mode)
        {
            case TraceMode.All:
                return true;
            case TraceMode.Folders:
                return Folders.Any(f => IsUnder(path, f));
            default:
                if (path.Length < 2 || path[1] != ':') return false;
                return Letters.Contains(char.ToUpperInvariant(path[0]));
        }
    }

    /// <summary>Старото име от MaxaVault (за по-лесно пренасяне на поправки).</summary>
    public bool IsContainerPath(string? path) => MatchesPath(path);

    /// <summary>
    /// Буквата на диск съвпада. В режим Folders – ако е дискът на някоя от папките, но това е само
    /// ПРИБЛИЗИТЕЛНО (вж. <see cref="DriveMatchIsApproximate"/>).
    /// </summary>
    public bool MatchesDrive(char letter)
    {
        letter = char.ToUpperInvariant(letter);
        return Mode switch
        {
            TraceMode.All => true,
            TraceMode.Folders => Folders.Any(f => char.ToUpperInvariant(f[0]) == letter),
            _ => Letters.Contains(letter),
        };
    }

    /// <summary>В режим „по папка“ съвпадение само по буква е приблизително – следата е съмнителна.</summary>
    public bool DriveMatchIsApproximate => Mode == TraceMode.Folders;

    internal static bool IsUnder(string path, string folder)
    {
        path = path.Replace('/', '\\');
        if (!path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return false;
        return path.Length == folder.Length || folder.EndsWith('\\') || path[folder.Length] == '\\';
    }

    /// <summary>Серийният номер на тома с тази буква (само докато е свързан) или null.</summary>
    public static uint? SerialOf(char letter)
    {
        var sb = new System.Text.StringBuilder(261);
        var fs = new System.Text.StringBuilder(261);
        return GetVolumeInformation($"{letter}:\\", sb, sb.Capacity, out uint serial, out _, out _, fs, fs.Capacity)
            ? serial : null;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformation(string root, System.Text.StringBuilder name, int nameSize,
        out uint serial, out uint maxComponent, out uint flags, System.Text.StringBuilder fsName, int fsNameSize);
}

/// <summary>Източник на следи (регистър, файлове ...).</summary>
public interface ITraceSource
{
    IEnumerable<TraceItem> Find(TraceContext ctx);
}

/// <summary>Резултат от почистването.</summary>
public sealed record CleanupResult(int Removed, IReadOnlyList<(TraceItem Item, string Error)> Failed)
{
    /// <summary>MaxaWipe: заети файлове, маркирани за изтриване при рестарт.</summary>
    public int PendingReboot { get; init; }
    /// <summary>MaxaWipe: сборът от размерите на махнатите елементи.</summary>
    public long FreedBytes { get; init; }
}
