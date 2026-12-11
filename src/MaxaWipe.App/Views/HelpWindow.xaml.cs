using System.Windows;
using System.Windows.Controls;
using MaxaWipe.App.Localization;

namespace MaxaWipe.App.Views;

/// <summary>Стъпка 9: „Помощ“ – раздели заглавие + текст (Guide_*_T / Guide_*_B в ресурсите).</summary>
public partial class HelpWindow : Window
{
    /// <summary>Разделите по ред. Тестът проверява, че всеки има заглавие и текст на двата езика.</summary>
    public static readonly string[] SectionKeys =
        ["Start", "Programs", "Uninstall", "General", "Levels", "Marks", "Reboot", "Restore", "Never", "Privacy"];

    public HelpWindow()
    {
        InitializeComponent();
        foreach (var k in SectionKeys)
        {
            var t = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 10, 0, 4), TextWrapping = TextWrapping.Wrap };
            t.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding($"[Guide_{k}_T]") { Source = Loc.Instance });
            var b = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
            b.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding($"[Guide_{k}_B]") { Source = Loc.Instance });
            Sections.Children.Add(t);
            Sections.Children.Add(b);
        }
    }

    private void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
