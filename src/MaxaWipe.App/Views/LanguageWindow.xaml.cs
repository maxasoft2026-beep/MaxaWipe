using System.Windows;

namespace MaxaWipe.App.Views;

/// <summary>Избор на език при първото пускане.</summary>
public partial class LanguageWindow : Window
{
    public string SelectedLanguage { get; private set; } = "en";

    public LanguageWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => EnButton.Focus(); // English – избран по подразбиране
    }

    private void Bg_Click(object sender, RoutedEventArgs e) { SelectedLanguage = "bg"; DialogResult = true; }
    private void En_Click(object sender, RoutedEventArgs e) { SelectedLanguage = "en"; DialogResult = true; }
}
