namespace MaxaWipe.Core.Programs;

/// <summary>Откъде е записът на програмата.</summary>
public enum ProgramSource
{
    /// <summary>HKLM, 64-битови програми.</summary>
    Machine64,
    /// <summary>HKLM\WOW6432Node, 32-битови програми.</summary>
    Machine32,
    /// <summary>HKCU – инсталирана само за текущия потребител.</summary>
    User,
    /// <summary>Приложение от Microsoft Store.</summary>
    Store,
}

/// <summary>Една инсталирана програма (като ред в „Програми и компоненти“ или „Настройки → Приложения“).</summary>
public sealed record InstalledProgram
{
    /// <summary>Уникален ключ: източник + име на ключа в регистъра (или PackageFullName за Store).</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    /// <summary>Размерът според Windows (EstimatedSize, в байтове) или null.</summary>
    public long? EstimatedSize { get; init; }
    public string InstallLocation { get; init; } = "";
    public string UninstallString { get; init; } = "";
    public string QuietUninstallString { get; init; } = "";
    /// <summary>„път,индекс“ на иконата (DisplayIcon) или пътя до логото на Store приложението.</summary>
    public string Icon { get; init; } = "";
    /// <summary>Инсталирана с Windows Installer (MSI).</summary>
    public bool IsMsi { get; init; }
    public ProgramSource Source { get; init; }
    /// <summary>Само за Store: PackageFamilyName (папката с данни е %LOCALAPPDATA%\Packages\&lt;PFN&gt;).</summary>
    public string PackageFamilyName { get; init; } = "";
    /// <summary>Само за Store: PackageFullName (за деинсталиране в стъпка 4).</summary>
    public string PackageFullName { get; init; } = "";

    public bool IsStore => Source == ProgramSource.Store;
}
