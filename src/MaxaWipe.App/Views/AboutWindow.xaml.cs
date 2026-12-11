using System.Windows;
using MaxaWipe.Core;

namespace MaxaWipe.App.Views;

/// <summary>Стъпка 9: „Относно“. Програмата сама не се свързва с интернет – линкът за дарения отваря браузъра.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"{AppInfo.VersionText}  {AppInfo.Signature}";
        DonateLine.Visibility = string.IsNullOrEmpty(AppInfo.DonationUrl) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Donate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(AppInfo.DonationUrl)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppInfo.DonationUrl) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
