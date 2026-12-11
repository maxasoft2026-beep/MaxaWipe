using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using MaxaWipe.App.Localization;

namespace MaxaWipe.App.Controls;

/// <summary>
/// Кръгчето (?) до всяка функция и настройка. При посочване показва обяснение (какво прави,
/// кога се ползва, рискове) на избрания език. В XAML: &lt;c:HelpMark Key="Help_SaveOnPanic"/&gt;
/// </summary>
public sealed class HelpMark : Border
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.Register(
        nameof(Key), typeof(string), typeof(HelpMark), new PropertyMetadata(null, OnKeyChanged));

    public string? Key
    {
        get => (string?)GetValue(KeyProperty);
        set => SetValue(KeyProperty, value);
    }

    private readonly TextBlock _tipText = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };

    public HelpMark()
    {
        Width = 18;
        Height = 18;
        CornerRadius = new CornerRadius(9);
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, SystemColors.GrayTextBrushKey);
        Background = Brushes.Transparent;
        Margin = new Thickness(6, 0, 0, 0);
        VerticalAlignment = VerticalAlignment.Center;
        Cursor = Cursors.Help;
        Focusable = false;
        Child = new TextBlock
        {
            Text = "?", FontSize = 11, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip = new ToolTip { Content = _tipText };
        ToolTipService.SetInitialShowDelay(this, 100);
        ToolTipService.SetShowDuration(this, 60000);
    }

    private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var m = (HelpMark)d;
        m._tipText.SetBinding(TextBlock.TextProperty,
            new Binding($"[{e.NewValue}]") { Source = Loc.Instance, Mode = BindingMode.OneWay });
    }
}
