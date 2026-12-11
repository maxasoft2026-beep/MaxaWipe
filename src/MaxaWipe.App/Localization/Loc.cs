using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace MaxaWipe.App.Localization;

/// <summary>
/// Текстовете на интерфейса. В XAML: Text="{l:T Ключ}".
/// Смяната на езика обновява целия прозорец веднага, без рестарт.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    // Внимание: езиците трябва да са преди Instance (статичните полета се създават по ред).
    public static readonly CultureInfo Bulgarian = new("bg");
    public static readonly CultureInfo English = new("en");

    public static Loc Instance { get; } = new();

    private readonly ResourceManager _rm =
        new("MaxaWipe.App.Resources.Strings", typeof(Loc).Assembly);

    private CultureInfo _culture;

    private Loc()
    {
        // По подразбиране – езикът на Windows, ако е български; иначе английски.
        _culture = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "bg" ? Bulgarian : English;
    }

    public CultureInfo Culture
    {
        get => _culture;
        set
        {
            if (Equals(_culture, value)) return;
            _culture = value;
            CultureInfo.CurrentUICulture = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
        }
    }

    public string this[string key] => _rm.GetString(key, _culture) ?? $"[{key}]";

    public string Format(string key, params object[] args) =>
        string.Format(_culture, this[key], args);

    public event PropertyChangedEventHandler? PropertyChanged;
}
