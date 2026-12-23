using System.IO;
using System.Text.Json;

namespace MaxaWipe.App.Settings;

/// <summary>
/// Настройките на програмата. Записват се в %APPDATA%\MaxaWipe\settings.json или до програмата,
/// ако до нея има файл portable.txt (преносим режим). Без лични данни, без списъци с изтрити неща.
/// </summary>
public sealed class AppSettings
{
    /// <summary>„en“ или „bg“. По подразбиране английски (общото правило от 29.11.2026).</summary>
    public string Language { get; set; } = "en";

    // ---- Стъпка 9 ----

    /// <summary>„system“ (като Windows), „light“ или „dark“.</summary>
    public string Theme { get; set; } = "system";

    /// <summary>„Сигурно изтриване“ отметнато при отваряне.</summary>
    public bool SecureByDefault { get; set; }

    /// <summary>Временните файлове – отметнати от тази възраст нагоре (часове): 1, 24 или 168.</summary>
    public int TempMinAgeHours { get; set; } = 24;

    /// <summary>Непознатите кешове – най-малкият показван размер (МБ): 1, 10 или 100.</summary>
    public int UnknownMinSizeMb { get; set; } = 1;

    /// <summary>Папки, които никога не се предлагат за почистване.</summary>
    public List<string> Exclusions { get; set; } = [];

    /// <summary>„Направи точка за възстановяване“ отметнато при деинсталиране.</summary>
    public bool RestorePointByDefault { get; set; } = true;

    /// <summary>Тихо обновяване (само за инсталираната програма).</summary>
    public bool AutoUpdate { get; set; } = true;

    public static readonly int[] TempAgeChoices = [1, 24, 168];
    public static readonly int[] UnknownSizeChoices = [1, 10, 100];

    /// <summary>Невалидните стойности (ръчно променен файл) → по подразбиране.</summary>
    public AppSettings Normalized()
    {
        if (Language is not ("en" or "bg")) Language = "en";
        if (Theme is not ("system" or "light" or "dark")) Theme = "system";
        if (!TempAgeChoices.Contains(TempMinAgeHours)) TempMinAgeHours = 24;
        if (!UnknownSizeChoices.Contains(UnknownMinSizeMb)) UnknownMinSizeMb = 1;
        Exclusions = (Exclusions ?? []).Where(e => !string.IsNullOrWhiteSpace(e) && e.Trim().Length > 3)
            .Select(e => e.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return this;
    }

    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Json))!.Normalized();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static bool IsPortable => File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"));

    public static string FilePath => IsPortable
        ? Path.Combine(AppContext.BaseDirectory, "settings.json")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MaxaWipe", "settings.json");

    public static bool Exists => File.Exists(FilePath);

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return Parse(File.ReadAllText(FilePath));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new();
    }

    /// <summary>От текст (празен/повреден → по подразбиране; липсващите полета → по подразбиране).</summary>
    public static AppSettings Parse(string json)
    {
        try { return (JsonSerializer.Deserialize<AppSettings>(json) ?? new()).Normalized(); }
        catch (JsonException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }
}
