using System.Windows;
using MaxaWipe.App.General;
using MaxaWipe.App.Localization;
using MaxaWipe.Cleanup;
using MaxaWipe.Core;

namespace MaxaWipe.App.Views;

/// <summary>
/// Преглед „на сухо“ преди почистване на програми: група = програма, вътре – папките с кеш/логове/сривове.
/// Маха се само отметнатото, след потвърждение. Една и съща папка (напр. от два записа на Edge) – веднъж.
/// </summary>
public partial class CleanPreviewWindow : Window
{
    private readonly List<CategoryNode> _nodes;
    private readonly TraceContext _ctx;

    /// <summary>Резултатът, ако е почиствано.</summary>
    public CleanupResult? Result { get; private set; }

    public CleanPreviewWindow(IEnumerable<(string Group, TraceItem Item)> items, TraceContext ctx)
    {
        InitializeComponent();
        _ctx = ctx;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _nodes = items.Where(x => seen.Add(x.Item.Detail))
            .GroupBy(x => x.Group)
            .Select(g => new CategoryNode(g.Key, g.Select(x => x.Item).OrderByDescending(i => i.Size), showCategory: true) { IsExpanded = true })
            .ToList();
        foreach (var n in _nodes) n.SelectionChanged += UpdateTotals;
        Tree.ItemsSource = _nodes;
        UpdateTotals();
        Loc.Instance.PropertyChanged += (_, _) => UpdateTotals();
    }

    private List<TraceItem> Selected() => _nodes.SelectMany(n => n.Items).Where(i => i.IsChecked).Select(i => i.Trace).ToList();

    private void UpdateTotals()
    {
        var sel = Selected();
        Totals.Text = Loc.Instance.Format("Gen_Selected", sel.Count, Format.Size(sel.Sum(i => i.Size)));
        CleanButton.IsEnabled = sel.Count > 0;
    }

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        if (MessageBox.Show(this, Loc.Instance.Format("Gen_Confirm", sel.Count, Format.Size(sel.Sum(i => i.Size))),
                AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        // Пароли – ВТОРО потвърждение (необратимо).
        var pw = sel.Where(i => i.Category == ProgramDataScanner.CategoryPasswords).Select(i => i.Location).Distinct().ToList();
        if (pw.Count > 0 && MessageBox.Show(this, Loc.Instance.Format("Prog_ConfirmPasswords", string.Join("\n", pw)),
                AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Exclamation, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _ctx.Secure = SecureBox.IsChecked == true;
        IsEnabled = false;
        Cursor = System.Windows.Input.Cursors.Wait;
        try { Result = await Task.Run(() => TraceCleaner.Execute(sel)); }
        finally { IsEnabled = true; Cursor = null; }
        MessageBox.Show(this, Summary(Result), AppInfo.Name, MessageBoxButton.OK,
            Result.Failed.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        DialogResult = true;
    }

    /// <summary>Обобщението след почистване (общо за двата раздела).</summary>
    public static string Summary(CleanupResult r)
    {
        var msg = Loc.Instance.Format("Gen_Done", r.Removed, Format.Size(r.FreedBytes));
        if (r.PendingReboot > 0) msg += "\n" + Loc.Instance.Format("Gen_DonePending", r.PendingReboot);
        if (r.Failed.Count > 0)
        {
            msg += "\n" + Loc.Instance.Format("Gen_DoneFailed", r.Failed.Count);
            foreach (var (item, err) in r.Failed.Take(8)) msg += $"\n  • {item.Detail}: {err}";
            if (r.Failed.Count > 8) msg += "\n  …";
        }
        return msg;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = Result != null;
}
