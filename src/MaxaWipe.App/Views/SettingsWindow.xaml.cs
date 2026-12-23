using System.Windows;
using System.Windows.Controls;
using MaxaWipe.App.Localization;
using MaxaWipe.App.Settings;

namespace MaxaWipe.App.Views;

/// <summary>
/// Стъпка 9: „Настройки“. Работи върху копие – записва се само с „OK“; езикът и темата се прилагат веднага
/// след „OK“ (без рестарт).
/// </summary>
public partial class SettingsWindow : Window
{
    private AppSettings _s = App.Settings.Clone();

    /// <summary>Сменени са праговете или изключенията – общото почистване трябва да се потърси наново.</summary>
    public bool CleanupChanged { get; private set; }

    public SettingsWindow()
    {
        InitializeComponent();
        Show(_s);
        UpdateLine.Visibility = App.CanInstallUpdates ? Visibility.Visible : Visibility.Collapsed;
        WhereText.Text = Loc.Instance.Format(AppSettings.IsPortable ? "Set_WherePortable" : "Set_Where", AppSettings.FilePath);
    }

    private void Show(AppSettings s)
    {
        Select(LanguageBox, s.Language);
        Select(ThemeBox, s.Theme);
        UpdateBox.IsChecked = s.AutoUpdate;
        SecureBox.IsChecked = s.SecureByDefault;
        Select(TempAgeBox, s.TempMinAgeHours.ToString());
        Select(UnknownMinBox, s.UnknownMinSizeMb.ToString());
        ExclList.ItemsSource = null;
        ExclList.ItemsSource = s.Exclusions;
        RestoreBox.IsChecked = s.RestorePointByDefault;
    }

    private static void Select(ComboBox box, string tag) =>
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? box.Items[0];

    private static string TagOf(ComboBox box) => (string)((ComboBoxItem)box.SelectedItem).Tag;

    private void AddExcl_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Loc.Instance["Set_AddFolder"], Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FolderNames)
            if (f.Length > 3 && !_s.Exclusions.Any(x => x.Equals(f, StringComparison.OrdinalIgnoreCase)))
                _s.Exclusions.Add(f);
        ExclList.ItemsSource = null;
        ExclList.ItemsSource = _s.Exclusions;
    }

    private void RemoveExcl_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in ExclList.SelectedItems.Cast<string>().ToList()) _s.Exclusions.Remove(f);
        ExclList.ItemsSource = null;
        ExclList.ItemsSource = _s.Exclusions;
    }

    /// <summary>Стойностите по подразбиране (изключенията остават – те са избор на потребителя).</summary>
    private void Defaults_Click(object sender, RoutedEventArgs e)
    {
        var d = new AppSettings { Language = TagOf(LanguageBox), Exclusions = _s.Exclusions };
        Show(d);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var old = App.Settings;
        _s.Language = TagOf(LanguageBox);
        _s.Theme = TagOf(ThemeBox);
        _s.AutoUpdate = UpdateBox.IsChecked == true;
        _s.SecureByDefault = SecureBox.IsChecked == true;
        _s.TempMinAgeHours = int.Parse(TagOf(TempAgeBox));
        _s.UnknownMinSizeMb = int.Parse(TagOf(UnknownMinBox));
        _s.RestorePointByDefault = RestoreBox.IsChecked == true;
        _s.Normalized();

        CleanupChanged = old.TempMinAgeHours != _s.TempMinAgeHours || old.UnknownMinSizeMb != _s.UnknownMinSizeMb ||
                         !old.Exclusions.SequenceEqual(_s.Exclusions, StringComparer.OrdinalIgnoreCase);
        App.Settings.Language = _s.Language;
        App.Settings.Theme = _s.Theme;
        App.Settings.AutoUpdate = _s.AutoUpdate;
        App.Settings.SecureByDefault = _s.SecureByDefault;
        App.Settings.TempMinAgeHours = _s.TempMinAgeHours;
        App.Settings.UnknownMinSizeMb = _s.UnknownMinSizeMb;
        App.Settings.Exclusions = _s.Exclusions;
        App.Settings.RestorePointByDefault = _s.RestorePointByDefault;
        App.TrySave();

        App.ApplyTheme(_s.Theme);
        Loc.Instance.Culture = _s.Language == "en" ? Loc.English : Loc.Bulgarian;
        DialogResult = true;
    }
}
