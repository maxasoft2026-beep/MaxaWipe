using System.Windows.Data;
using System.Windows.Markup;

namespace MaxaWipe.App.Localization;

/// <summary>
/// Превод в XAML: Text="{l:T Btn_Clean}". Обновява се веднага при смяна на езика.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
