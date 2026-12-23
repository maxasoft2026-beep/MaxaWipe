using System.Windows;
using MaxaWipe.App.Localization;
using MaxaWipe.Core;
using MaxaWipe.Core.Update;

namespace MaxaWipe.App.Views;

/// <summary>Стъпка 9: „Относно“. Ръчна проверка за обновление; линкът за дарения отваря браузъра.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"{AppInfo.VersionText}  {AppInfo.Signature}";
        DonateLine.Visibility = string.IsNullOrEmpty(AppInfo.DonationUrl) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Инсталираната програма сваля по-новата версия; преносимата само казва, че я има.</summary>
    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        UpdateText.Text = Loc.Instance["Upd_Checking"];
        var (result, version) = await Task.Run(() => App.Updates.CheckAsync(true, App.CanInstallUpdates));
        UpdateText.Text = result switch
        {
            UpdateResult.UpToDate => Loc.Instance["Upd_UpToDate"],
            UpdateResult.Ready => Loc.Instance.Format("Upd_Ready", version),
            UpdateResult.Available => Loc.Instance.Format("Upd_Available", version),
            _ => Loc.Instance["Upd_Failed"],
        };
        UpdateButton.IsEnabled = true;
    }

    private void Donate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(AppInfo.DonationUrl)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppInfo.DonationUrl) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
