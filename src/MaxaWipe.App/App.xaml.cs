using System.Windows;
using MaxaWipe.App.Localization;
using MaxaWipe.App.Settings;
using MaxaWipe.App.Views;
using MaxaWipe.Core;
using MaxaWipe.Core.Update;

namespace MaxaWipe.App;

public partial class App : Application
{
    /// <summary>Текущите настройки (без лични данни и пътища).</summary>
    public static AppSettings Settings { get; private set; } = new();

    private static Mutex? _single;

    /// <summary>Тихото обновяване.</summary>
    public static Updater Updates { get; } = new(new UpdaterOptions());

    /// <summary>Обновява се само инсталираната програма (има деинсталатор на Inno Setup), не преносимата.</summary>
    public static bool CanInstallUpdates { get; } =
        !AppSettings.IsPortable && System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    private bool _running, _windowsEnding;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Проба след обновяване: зарежда се всичко без прозорец; код 0 само ако е точно очакваната версия.
        if (e.Args is ["--self-check", var expected]) { Shutdown(SelfCheck(expected)); return; }
        if (CanInstallUpdates && Updates.InstallingNow()) { Shutdown(); return; }   // ще се отвори сама след обновяването

        // Само един екземпляр (два биха чистили/деинсталирали едно и също едновременно).
        _single = new Mutex(true, @"Local\MaxaWipe.App", out bool first);
        if (!first)
        {
            Shutdown();
            return;
        }

        // Грешките се показват, но НЕ се записват никъде (без логове).
        DispatcherUnhandledException += (_, ex) =>
        {
            MessageBox.Show(ex.Exception.Message, "MaxaWipe", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };

        bool firstRun = !AppSettings.Exists;
        Settings = AppSettings.Load();
        ApplyTheme(Settings.Theme);

        // Стъпка 10: езикът, избран в инсталатора ({app}\language.txt) – при първото пускане без въпрос.
        if (firstRun && InstallerLanguage() is { } fromSetup)
        {
            Settings.Language = fromSetup;
            TrySave();
            firstRun = false;
        }

        if (firstRun)
        {
            // Езикът се избира при първото пускане (English пръв). Ако инсталаторът е записал settings.json
            // с езика (стъпка 10), това не е първо пускане и не се пита.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var lang = new LanguageWindow();
            if (lang.ShowDialog() != true) { Shutdown(); return; }
            Settings.Language = lang.SelectedLanguage;
            TrySave();
            ShutdownMode = ShutdownMode.OnMainWindowClose;
        }

        Loc.Instance.Culture = Settings.Language == "en" ? Loc.English : Loc.Bulgarian;

        var main = new MainWindow();
        MainWindow = main;
        main.Show();
        _running = true;
        SessionEnding += (_, _) => _windowsEnding = true;
        if (CanInstallUpdates && Settings.AutoUpdate) _ = Task.Run(() => Updates.RunQuietAsync());
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // При изключване на Windows не се инсталира – свалената версия чака следващото затваряне.
        if (_running && !_windowsEnding && CanInstallUpdates) Updates.ApplyOnExit()?.Dispose();
        base.OnExit(e);
    }

    private static int SelfCheck(string expected)
    {
        try
        {
            if (AppInfo.VersionText != expected) return 2;
            Settings = AppSettings.Load();
            Loc.Instance.Culture = Settings.Language == "en" ? Loc.English : Loc.Bulgarian;
            _ = new MainWindow();
            _ = new SettingsWindow();
            return 0;
        }
        catch (Exception) { return 1; }
    }

    /// <summary>„en“/„bg“ от language.txt, записан от инсталатора до програмата, или null.</summary>
    public static string? InstallerLanguage()
    {
        try
        {
            var f = System.IO.Path.Combine(AppContext.BaseDirectory, "language.txt");
            if (!System.IO.File.Exists(f)) return null;
            var l = System.IO.File.ReadAllText(f).Trim().ToLowerInvariant();
            return l is "en" or "bg" ? l : null;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Темата: „system“ (като Windows), „light“, „dark“ – сменя се веднага, без рестарт.</summary>
    public static void ApplyTheme(string theme)
    {
#pragma warning disable WPF0001 // ThemeMode е „експериментален“ в .NET 9/10 (вече се ползва – ThemeMode="System" в App.xaml)
        Current.ThemeMode = theme switch { "light" => ThemeMode.Light, "dark" => ThemeMode.Dark, _ => ThemeMode.System };
#pragma warning restore WPF0001
    }

    /// <summary>Папките, които потребителят е изключил (стъпка 9).</summary>
    public static IReadOnlyCollection<string> Excluded => Settings.Exclusions;

    /// <summary>Добавя папка към изключенията и записва настройките.</summary>
    public static void AddExclusion(string folder)
    {
        folder = folder.Trim();
        if (folder.Length <= 3) return;
        if (Settings.Exclusions.Any(e => e.Equals(folder, StringComparison.OrdinalIgnoreCase))) return;
        Settings.Exclusions.Add(folder);
        TrySave();
    }

    /// <summary>Десен бутон върху ред в прегледа → „Никога не показвай това“ (с потвърждение).</summary>
    private void NeverShow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not General.ItemNode node || node.ExcludePath is not { } path) return;
        var owner = Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Current.MainWindow;
        if (MessageBox.Show(owner, Loc.Instance.Format("Gen_NeverShowConfirm", path), "MaxaWipe",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        AddExclusion(path);
        node.Hide();
    }

    public static bool IsAdmin =>
        new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

    public static void TrySave()
    {
        try { Settings.Save(); }
        catch (Exception ex)
        {
            MessageBox.Show(Loc.Instance["Err_SettingsSave"] + "\n" + ex.Message, "MaxaWipe",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
