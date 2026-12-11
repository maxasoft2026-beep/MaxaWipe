using System.Windows;
using System.Windows.Media;
using MaxaWipe.App.General;
using MaxaWipe.App.Localization;
using MaxaWipe.Cleanup;
using MaxaWipe.Core;
using MaxaWipe.Core.Programs;
using MaxaWipe.Core.Uninstall;

namespace MaxaWipe.App.Views;

/// <summary>
/// Пълно деинсталиране на ЕДНА програма: (програмата работи → затваряне) → точка за възстановяване →
/// собственият деинсталатор (или принудително) → остатъци „на сухо“ → почистване на отметнатото.
/// </summary>
public partial class UninstallWindow : Window
{
    private readonly InstalledProgram _p;
    private readonly bool _running;
    private readonly IReadOnlyList<string> _otherDirs;
    private readonly RestorePoint _rp = new();
    private bool _rpBegun;
    private CancellationTokenSource? _doneCts;
    private List<CategoryNode> _nodes = [];
    private readonly TraceContext _ctx = TraceContext.ForAll();

    /// <summary>Нещо е променено (програмата е махната или са изтрити остатъци) – списъкът трябва да се обнови.</summary>
    public bool Changed { get; private set; }

    public UninstallWindow(InstalledProgram p, bool running, IReadOnlyList<string> otherInstallDirs)
    {
        InitializeComponent();
        _p = p;
        _running = running;
        _otherDirs = otherInstallDirs;
        ProgName.Text = p.Version.Length == 0 || p.Name.Contains(p.Version) ? p.Name : $"{p.Name}  {p.Version}";
        Status.Text = Loc.Instance["Un_Intro"];
        RestoreBox.IsChecked = App.Settings.RestorePointByDefault; // стъпка 9
        Closing += (_, _) => { _doneCts?.Cancel(); EndRestorePoint(); };
    }

    private void Mark(int step, bool? ok)
    {
        var (s, t) = step switch { 1 => (S1, T1), 2 => (S2, T2), 3 => (S3, T3), _ => (S4, T4) };
        s.Text = ok switch { true => "✓", false => "✗", null => "…" };
        s.Foreground = ok == false ? (Brush)FindResource("DangerBrush") : ok == true ? (Brush)FindResource("BrandGreenBrush") : t.Foreground;
        t.FontWeight = ok == null ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private bool Ask(string key, params object[] args) =>
        MessageBox.Show(this, Loc.Instance.Format(key, args), AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
        == MessageBoxResult.Yes;

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        // След старта бутонът и „Принудително“ вече не трябват – мястото е за „Почисти остатъците“.
        StartButton.Visibility = Visibility.Collapsed;
        ForceBox.IsEnabled = false;
        ForceBox.Visibility = Visibility.Collapsed;
        RestoreBox.IsEnabled = false;
        RestoreBox.Visibility = Visibility.Collapsed;
        try { await RunAsync(); }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RunAsync()
    {
        var dir = _p.InstallLocation;

        // 0) Програмата работи → нормално затваряне; насила – само с потвърждение.
        if (_running)
        {
            if (!Ask("Un_AskClose", _p.Name)) { Status.Text = Loc.Instance["Un_Cancelled"]; return; }
            int left = await Task.Run(() => UninstallerRunner.CloseRunning(dir, force: false));
            if (left > 0)
            {
                if (!Ask("Un_AskKill", left)) { Status.Text = Loc.Instance["Un_Cancelled"]; return; }
                await Task.Run(() => UninstallerRunner.CloseRunning(dir, force: true));
            }
        }

        // 1) Точка за възстановяване – по избор (решение на Оги, 29.11.2026).
        if (RestoreBox.IsChecked != true) { S1.Text = "–"; T1.Text = Loc.Instance["Un_Step1Skipped"]; }
        else
        {
            Mark(1, null);
            Status.Text = Loc.Instance["Un_RestoreWorking"];
            var rp = await Task.Run(() => _rp.Begin($"MaxaWipe – преди деинсталиране на {_p.Name}"));
            if (rp == RestorePointResult.Created) { _rpBegun = true; Mark(1, true); }
            else
            {
                Mark(1, false);
                if (!Ask(rp == RestorePointResult.Disabled ? "Un_AskNoRestoreDisabled" : "Un_AskNoRestoreFailed", _rp.LastStatus))
                { Status.Text = Loc.Instance["Un_Cancelled"]; return; }
            }
        }

        // 2) Деинсталаторът (или принудително).
        bool forced = ForceBox.IsChecked == true;
        if (!forced)
        {
            Mark(2, null);
            Status.Text = Loc.Instance["Un_Running"];
            _doneCts = new CancellationTokenSource();
            DoneButton.Visibility = _p.IsStore ? Visibility.Collapsed : Visibility.Visible;
            var outcome = await UninstallerRunner.RunAsync(_p, _doneCts.Token);
            DoneButton.Visibility = Visibility.Collapsed;
            switch (outcome)
            {
                case UninstallerOutcome.Removed:
                    Mark(2, true); Changed = true; break;
                case UninstallerOutcome.StillInstalled:
                    Mark(2, false);
                    if (!Ask("Un_AskForceStill")) { Status.Text = Loc.Instance["Un_StillInstalled"]; EndRestorePoint(); return; }
                    forced = true; break;
                default:
                    Mark(2, false);
                    if (!Ask("Un_AskForceNoUninstaller")) { Status.Text = Loc.Instance["Un_Cancelled"]; EndRestorePoint(); return; }
                    forced = true; break;
            }
        }
        if (forced) { Mark(2, true); T2.Text = Loc.Instance["Un_Step2Forced"]; }

        // 3) Остатъци „на сухо“.
        Mark(3, null);
        Status.Text = Loc.Instance["Un_Searching"];
        var target = new UninstallTarget(_p.Name, _p.Publisher, UninstallHelpers.InstallDir(_p), _p.PackageFamilyName,
            UninstallHelpers.UninstallKeyFor(_p));
        var items = await Task.Run(() => Exclusions.Filter(
            new LeftoverFinder(LeftoverEnvironment.ForWindows(_otherDirs)).Find(target, _ctx), App.Excluded)); // стъпка 9
        Mark(3, true);
        ShowLeftovers(items);
    }

    private void ShowLeftovers(List<TraceItem> items)
    {
        _nodes = items.GroupBy(i => i.Category)
            .OrderBy(g => g.Key == LeftoverFinder.CatShared ? 1 : 0).ThenBy(g => g.Key)
            .Select(g => new CategoryNode(g.Key, g) { IsExpanded = true }).ToList();
        foreach (var n in _nodes) n.SelectionChanged += UpdateTotals;
        Tree.ItemsSource = _nodes;
        Mark(4, null);
        if (items.All(i => i.ReportOnly))
        {
            Status.Text = Loc.Instance["Un_NoLeftovers"];
            Mark(4, true);
            EndRestorePoint();
            return;
        }
        Status.Text = Loc.Instance["Un_LeftoversFound"];
        CleanButton.Visibility = Visibility.Visible;
        UpdateTotals();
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
        _ctx.Secure = SecureBox.IsChecked == true;
        CleanButton.IsEnabled = false;
        Tree.IsEnabled = false;
        var r = await Task.Run(() => TraceCleaner.Execute(sel));
        Changed = true;
        Mark(4, r.Failed.Count == 0);
        EndRestorePoint();
        Status.Text = CleanPreviewWindow.Summary(r);
        MessageBox.Show(this, CleanPreviewWindow.Summary(r), AppInfo.Name, MessageBoxButton.OK,
            r.Failed.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        CleanButton.Visibility = Visibility.Collapsed;
    }

    private void EndRestorePoint()
    {
        if (!_rpBegun) return;
        _rpBegun = false;
        _rp.End();
    }

    private void Done_Click(object sender, RoutedEventArgs e) => _doneCts?.Cancel();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
