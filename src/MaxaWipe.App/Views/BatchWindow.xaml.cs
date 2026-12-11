using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using MaxaWipe.App.General;
using MaxaWipe.App.Localization;
using MaxaWipe.Cleanup;
using MaxaWipe.Core;
using MaxaWipe.Core.Programs;
using MaxaWipe.Core.Uninstall;

namespace MaxaWipe.App.Views;

/// <summary>
/// MaxaWipe (стъпка 5): групово деинсталиране – „Деинсталирай избраните“ и „Почисти и деинсталирай“.
/// (работещите → един въпрос) → (точка за възстановяване по избор – една за групата) → опашка (тихо, където може)
/// → един въпрос за принудително за всички неуспешни → ОБЩ преглед на остатъците по програми (+ следите от
/// използването при „Почисти и деинсталирай“) → почистване → обобщение по програми.
/// </summary>
public partial class BatchWindow : Window
{
    /// <summary>Ред в опашката (за таблицата).</summary>
    public sealed class Row(BatchItem item) : INotifyPropertyChanged
    {
        public BatchItem Item { get; } = item;
        public string Name => Item.Program.Name;
        private string _extra = "";
        /// <summary>Избрано е принудително деинсталиране (остава видимо и след почистването).</summary>
        public bool Forced { get; set; }
        public string StateText
        {
            get
            {
                var s = Loc.Instance["Batch_St_" + Item.State];
                if (Item.State == BatchState.Removed && Item.Silent) s += " " + Loc.Instance["Batch_SilentMark"];
                if (Forced) s += " · " + Loc.Instance["Batch_Forced"];
                if (Item.Reboot) s += " · " + Loc.Instance["Batch_Reboot"];
                return _extra.Length > 0 ? s + " · " + _extra : s;
            }
        }
        public void SetExtra(string text) { _extra = text; Refresh(); }
        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StateText)));
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly BatchQueue _queue;
    private readonly ObservableCollection<Row> _rows;
    private readonly bool _usage;
    private readonly HashSet<string> _runningIds;
    private readonly IReadOnlyList<InstalledProgram> _all;
    private readonly RestorePoint _rp = new();
    private bool _rpBegun;
    private CancellationTokenSource _doneCts = new();
    private List<CategoryNode> _nodes = [];
    private readonly TraceContext _ctx = TraceContext.ForAll();
    private readonly Dictionary<string, (string Dir, List<string> Exes)> _before = [];

    /// <summary>Нещо е променено – списъкът трябва да се обнови.</summary>
    public bool Changed { get; private set; }

    /// <param name="usage">„Почисти и деинсталирай“ – и следите от използването.</param>
    /// <param name="all">Всички инсталирани програми (за защитата „папка с друга програма“).</param>
    public BatchWindow(IReadOnlyList<InstalledProgram> programs, bool usage, IEnumerable<string> runningIds, IReadOnlyList<InstalledProgram> all)
    {
        InitializeComponent();
        _queue = new BatchQueue(programs);
        _usage = usage;
        _runningIds = runningIds.ToHashSet();
        _all = all;
        _rows = new ObservableCollection<Row>(_queue.Items.Select(i => new Row(i)));
        Queue.ItemsSource = _rows;
        _queue.Changed += it => _rows.First(r => r.Item == it).Refresh();
        Header.Text = Loc.Instance.Format(usage ? "Batch_HeaderUsage" : "Batch_Header", programs.Count);
        Status.Text = Loc.Instance[usage ? "Batch_IntroUsage" : "Batch_Intro"];
        RestoreBox.IsChecked = App.Settings.RestorePointByDefault; // стъпка 9
        Closing += (_, e) =>
        {
            if (CancelButton.Visibility == Visibility.Visible) { e.Cancel = true; return; } // докато опашката работи
            EndRestorePoint();
        };
    }

    private bool Ask(string key, params object[] args) =>
        MessageBox.Show(this, Loc.Instance.Format(key, args), AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
        == MessageBoxResult.Yes;

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        StartButton.Visibility = Visibility.Collapsed;
        Options.IsEnabled = false;
        try { await RunAsync(); }
        catch (Exception ex) { Status.Text = ex.Message; MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { CancelButton.Visibility = Visibility.Collapsed; DoneButton.Visibility = Visibility.Collapsed; }
    }

    private async Task RunAsync()
    {
        var programs = _queue.Items.Select(i => i.Program).ToList();

        // Общи компоненти – изрично предупреждение.
        var shared = programs.Where(p => LeftoverFinder.IsSharedComponent(p.Name)).Select(p => p.Name).ToList();
        if (shared.Count > 0 && !Ask("Batch_AskShared", string.Join("\n", shared))) { Status.Text = Loc.Instance["Un_Cancelled"]; return; }

        // Работещите – един общ въпрос; насила – само с второ потвърждение.
        var running = programs.Where(p => _runningIds.Contains(p.Id)).ToList();
        if (running.Count > 0)
        {
            if (!Ask("Batch_AskClose", string.Join("\n", running.Select(p => p.Name)))) { Status.Text = Loc.Instance["Un_Cancelled"]; return; }
            int left = 0;
            foreach (var p in running) left += await Task.Run(() => UninstallerRunner.CloseRunning(UninstallHelpers.InstallDir(p), force: false));
            if (left > 0)
            {
                if (!Ask("Un_AskKill", left)) { Status.Text = Loc.Instance["Un_Cancelled"]; return; }
                foreach (var p in running) await Task.Run(() => UninstallerRunner.CloseRunning(UninstallHelpers.InstallDir(p), force: true));
            }
        }

        // Папката и exe файловете – ПРЕДИ деинсталирането (после ги няма; трябват за остатъците и Prefetch).
        foreach (var p in programs)
        {
            var dir = UninstallHelpers.InstallDir(p);
            _before[p.Id] = (dir, _usage ? UninstallHelpers.ExeNames(dir) : []);
        }

        // Точка за възстановяване – по избор, една за групата.
        if (RestoreBox.IsChecked == true)
        {
            Status.Text = Loc.Instance["Un_RestoreWorking"];
            var rp = await Task.Run(() => _rp.Begin($"MaxaWipe – преди деинсталиране на {programs.Count} програми"));
            if (rp == RestorePointResult.Created) _rpBegun = true;
            else if (!Ask(rp == RestorePointResult.Disabled ? "Un_AskNoRestoreDisabled" : "Un_AskNoRestoreFailed", _rp.LastStatus))
            { Status.Text = Loc.Instance["Un_Cancelled"]; return; }
        }

        // Опашката.
        Status.Text = Loc.Instance["Batch_Running"];
        CancelButton.Visibility = Visibility.Visible;
        DoneButton.Visibility = Visibility.Visible;
        await _queue.RunAsync(SilentBox.IsChecked == true, () => { _doneCts = new CancellationTokenSource(); return _doneCts.Token; });
        CancelButton.Visibility = Visibility.Collapsed;
        DoneButton.Visibility = Visibility.Collapsed;
        if (_queue.Removed.Any()) Changed = true;

        // Неуспешните – един въпрос за принудително за всички.
        var force = _queue.NeedForce.ToList();
        if (force.Count > 0 && Ask("Batch_AskForce", string.Join("\n", force.Select(f => f.Program.Name))))
            foreach (var f in force) { var row = _rows.First(r => r.Item == f); row.Forced = true; row.Refresh(); }
        else force.Clear();

        // Общ преглед на остатъците.
        var targets = _queue.Removed.Concat(force).ToList();
        if (targets.Count == 0) { Status.Text = Loc.Instance["Batch_NothingRemoved"]; EndRestorePoint(); return; }
        Status.Text = Loc.Instance["Un_Searching"];
        var others = _all.Where(a => !targets.Any(t => t.Program.Id == a.Id)).Select(a => a.InstallLocation).Where(d => d.Length > 3).ToList();
        var found = await Task.Run(() =>
        {
            var env = LeftoverEnvironment.ForWindows(others);
            var usageEnv = _usage ? UsageTraceEnvironment.ForWindows() : null;
            var res = new List<(string Group, TraceItem Item)>();
            foreach (var t in targets)
            {
                var p = t.Program;
                var (dir, exes) = _before[p.Id];
                foreach (var i in new LeftoverFinder(env).Find(new UninstallTarget(p.Name, p.Publisher, dir, p.PackageFamilyName,
                             UninstallHelpers.UninstallKeyFor(p)), _ctx))
                    res.Add((p.Name, i));
                if (usageEnv != null)
                    foreach (var i in new UsageTraceFinder(usageEnv).Find(dir, exes)) res.Add((p.Name, i));
            }
            return res.Where(x => !Exclusions.IsExcluded(x.Item, App.Excluded)).ToList(); // стъпка 9
        });
        ShowLeftovers(found);
    }

    private void ShowLeftovers(List<(string Group, TraceItem Item)> found)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _nodes = found.Where(x => x.Item.ReportOnly || seen.Add(x.Item.Category + "|" + x.Item.Location + "|" + x.Item.Detail))
            .GroupBy(x => x.Group)
            .Select(g => new CategoryNode(g.Key, g.Select(x => x.Item), showCategory: true) { IsExpanded = true }).ToList();
        foreach (var n in _nodes) n.SelectionChanged += UpdateTotals;
        Tree.ItemsSource = _nodes;
        if (found.All(x => x.Item.ReportOnly))
        {
            Status.Text = Loc.Instance["Un_NoLeftovers"];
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
        // Почистване по програми – за обобщението.
        var byProgram = _nodes.ToDictionary(n => n.Raw, n => n.Items.Where(i => i.IsChecked).Select(i => i.Trace).ToList());
        var results = await Task.Run(() => byProgram.ToDictionary(kv => kv.Key, kv => TraceCleaner.Execute(kv.Value)));
        Changed = true;
        EndRestorePoint();
        foreach (var row in _rows)
        {
            if (results.TryGetValue(row.Name, out var r))
                row.SetExtra(Loc.Instance.Format("Batch_Cleaned", r.Removed) +
                             (r.PendingReboot > 0 ? " · " + Loc.Instance.Format("Batch_Pending", r.PendingReboot) : "") +
                             (r.Failed.Count > 0 ? " · " + Loc.Instance.Format("Batch_Failed", r.Failed.Count) : ""));
            else if (row.Item.State == BatchState.Removed || row.Forced)
                row.SetExtra(Loc.Instance["Batch_NoLeftovers"]); // деинсталаторът е махнал всичко
        }
        var total = new CleanupResult(results.Values.Sum(r => r.Removed), results.Values.SelectMany(r => r.Failed).ToList())
            { PendingReboot = results.Values.Sum(r => r.PendingReboot), FreedBytes = results.Values.Sum(r => r.FreedBytes) };
        var msg = CleanPreviewWindow.Summary(total);
        if (_queue.Items.Any(i => i.Reboot)) msg += "\n\n" + Loc.Instance["Batch_RebootNote"];
        Status.Text = msg;
        MessageBox.Show(this, msg, AppInfo.Name, MessageBoxButton.OK, total.Failed.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        CleanButton.Visibility = Visibility.Collapsed;
    }

    private void EndRestorePoint()
    {
        if (!_rpBegun) return;
        _rpBegun = false;
        _rp.End();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _queue.Cancel();
        CancelButton.IsEnabled = false;
        Status.Text = Loc.Instance["Batch_Cancelling"];
    }

    private void Done_Click(object sender, RoutedEventArgs e) => _doneCts.Cancel();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
