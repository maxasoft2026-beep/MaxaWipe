namespace MaxaWipe.Core;

/// <summary>Обща информация за програмата (име, версия).</summary>
public static class AppInfo
{
    public const string Name = "MaxaWipe";

    /// <summary>Подпис на програмата – в „Относно“ и в лентата на състоянието.</summary>
    public const string Signature = "by MaxaSoft";

    /// <summary>
    /// Страница за дарения на сайта Maxa Soft (отваря се в браузъра; програмата сама не се свързва с интернет).
    /// ВРЕМЕННО: началната страница на сайта, докато страницата за дарения не е готова –
    /// тогава се сменя само този ред. Обща с MaxaVault.
    /// </summary>
    public static readonly string? DonationUrl = "https://maxasoft.app/";

    /// <summary>Версията идва от Directory.Build.props.</summary>
    public static Version Version =>
        typeof(AppInfo).Assembly.GetName().Version ?? new Version(0, 0, 0);

    public static string VersionText => $"{Version.Major}.{Version.Minor}.{Version.Build}";
}
