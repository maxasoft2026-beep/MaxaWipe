using System.Windows;
using System.IO;
using MaxaWipe.App.General;
using MaxaWipe.App.ProgramsView;
using MaxaWipe.Core.Programs;
using MaxaWipe.App.Localization;
using MaxaWipe.Cleanup;
using MaxaWipe.Core;

namespace MaxaWipe.App;

/// <summary>Главният прозорец: раздели „Програми“ и „Общо почистване“. Функциите идват в следващите стъпки.</summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        UpdateStatus();
        NotAdminBanner.Visibility = App.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
        SecureBox.IsChecked = App.Settings.SecureByDefault; // стъпка 9
        Loc.Instance.PropertyChanged += (_, _) => { UpdateStatus(); UpdateTotals(); UpdateProgTotals(); };
        Loaded += async (_, _) => await LoadProgramsAsync();
    }

    // ---- Програми ----

    private readonly System.Collections.ObjectModel.ObservableCollection<ProgramRow> _rows = [];
    private System.ComponentModel.ICollectionView? _view;
    private CancellationTokenSource? _loadCts;

    /// <summary>
    /// Зареждане на три етапа: програмите от регистъра (веднага) → Store (няколко секунди) →
    /// във фонов поток: работещи, икони, размер, какво може да се почисти (ред по ред).
    /// </summary>
    private async Task LoadProgramsAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var ct = cts.Token;
        RefreshButton.IsEnabled = false;
        _rows.Clear();
        if (_view == null)
        {
            _view = System.Windows.Data.CollectionViewSource.GetDefaultView(_rows);
            _view.Filter = o => Matches((ProgramRow)o);
            _view.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(ProgramRow.Name), System.ComponentModel.ListSortDirection.Ascending));
            ProgramsGrid.ItemsSource = _view;
        }
        try
        {
            ProgStatus.Text = Loc.Instance["Prog_Loading"];
            var reg = await Task.Run(() =>
            {
                using var m64 = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
                using var m32 = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32);
                using var cu = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Registry64);
                return InstalledPrograms.ReadRegistry([(m64, InstalledPrograms.UninstallPath, ProgramSource.Machine64),
                    (m32, InstalledPrograms.UninstallPath, ProgramSource.Machine32), (cu, InstalledPrograms.UninstallPath, ProgramSource.User)]);
            }, ct);
            AddRows(reg);
            var store = await Task.Run(StoreApps.Read, ct);
            if (ct.IsCancellationRequested) return;
            AddRows(store);

            var running = await Task.Run(InstalledPrograms.RunningExePaths, ct);
            var scanner = new ProgramDataScanner();
            var known = new MaxaWipe.Cleanup.Known.KnownFinder(MaxaWipe.Cleanup.Known.KnownDb.Load());
            var ctx = TraceContext.ForAll();
            var rows = _rows.ToList();
            for (int i = 0; i < rows.Count && !ct.IsCancellationRequested; i++)
            {
                var r = rows[i];
                ProgStatus.Text = Loc.Instance.Format("Prog_Scanning", i + 1, rows.Count);
                var (size, isRunning, items) = await Task.Run(() =>
                {
                    var p = r.Program;
                    bool run = InstalledPrograms.IsRunning(p, running);
                    long? s = p.EstimatedSize;
                    if (s == null && p.InstallLocation.Length > 3 && Directory.Exists(p.InstallLocation))
                        s = FileTools.Measure(p.InstallLocation).Size;
                    var found = scanner.Find(new ProgramRef(p.Name, p.Publisher, p.InstallLocation, p.PackageFamilyName), ctx, run);
                    found.AddRange(known.Find(p.Name, ctx, run)); // позната база: история, бисквитки, пароли…
                    return (s, run, Exclusions.Filter(found, App.Excluded)); // стъпка 9: изключените папки – не
                }, ct);
                r.Icon = ProgramIcons.Load(r.Program); // в основния поток – WPF не прави картинки във фонов поток
                var kp = known.For(r.Program.Name);
                r.KnownNote = string.Join(" ", kp.Select(k => k.Note).Where(n => !string.IsNullOrEmpty(n)));
                if (r.KnownNote.Length == 0 && kp.Any(k => k.Kind is "chromium" or "firefox")) r.KnownNote = Loc.Instance["Prog_SyncNote"];
                r.IsKnown = kp.Count > 0;
                if (size != null) r.SetSize(size);
                r.IsRunning = isRunning;
                r.SetItems(items);
            }
            ProgStatus.Text = Loc.Instance.Format("Prog_Count", _rows.Count, _rows.Count(r => r.Program.IsStore));
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_loadCts == cts) RefreshButton.IsEnabled = true;
            UpdateProgTotals();
        }
    }

    private void AddRows(IEnumerable<InstalledProgram> list)
    {
        foreach (var p in list)
        {
            var row = new ProgramRow(p);
            row.CheckedChanged += UpdateProgTotals;
            row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ProgramRow.CleanableText)) UpdateProgTotals(); };
            _rows.Add(row);
        }
        ProgStatus.Text = Loc.Instance.Format("Prog_Count", _rows.Count, _rows.Count(r => r.Program.IsStore));
    }

    private bool Matches(ProgramRow r)
    {
        var q = SearchBox.Text.Trim();
        return q.Length == 0 || r.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                             || r.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    private void Search_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => _view?.Refresh();

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadProgramsAsync();

    private void Programs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var r = ProgramsGrid.SelectedItem as ProgramRow;
        DetailsPanel.DataContext = r;
        DetailsPanel.Visibility = r == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateProgTotals()
    {
        var chk = _rows.Where(r => r.IsChecked).ToList();
        ProgTotals.Text = chk.Count == 0 ? "" : Loc.Instance.Format("Prog_Checked", chk.Count,
            Format.Size(chk.Sum(r => r.SelectedTraces().Sum(t => t.Size))));
        CleanSelectedButton.IsEnabled = chk.Any(r => r.SelectedTraces().Any());
        UninstallSelectedButton.IsEnabled = chk.Count > 0;
        CleanAndUninstallButton.IsEnabled = chk.Count > 0;
    }

    private void UninstallSelected_Click(object sender, RoutedEventArgs e) => RunBatch(usage: false);
    private void CleanAndUninstall_Click(object sender, RoutedEventArgs e) => RunBatch(usage: true);

    /// <summary>Групово деинсталиране на отметнатите (стъпка 5).</summary>
    private async void RunBatch(bool usage)
    {
        var chk = _rows.Where(r => r.IsChecked).ToList();
        if (chk.Any(r => Views.UninstallHelpers.IsSelf(r.Program)))
        {
            // Стъпка 10: самият MaxaWipe се маха от опашката (само от Windows).
            MessageBox.Show(this, Loc.Instance["Prog_SelfUninstall"], AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            chk = chk.Where(r => !Views.UninstallHelpers.IsSelf(r.Program)).ToList();
        }
        if (chk.Count == 0) return;
        var win = new Views.BatchWindow(chk.Select(r => r.Program).ToList(), usage,
            chk.Where(r => r.IsRunning).Select(r => r.Program.Id), _rows.Select(r => r.Program).ToList()) { Owner = this };
        win.ShowDialog();
        if (win.Changed) await LoadProgramsAsync();
    }

    private void CleanThis_Click(object sender, RoutedEventArgs e)
    {
        if (ProgramsGrid.SelectedItem is ProgramRow r) CleanPrograms([r]);
    }

    private void CleanSelected_Click(object sender, RoutedEventArgs e) => CleanPrograms(_rows.Where(r => r.IsChecked).ToList());

    /// <summary>Пълно деинсталиране на избраната програма (стъпка 4). После – новият списък.</summary>
    private async void UninstallThis_Click(object sender, RoutedEventArgs e)
    {
        if (ProgramsGrid.SelectedItem is not ProgramRow r) return;
        // Стъпка 10: MaxaWipe не деинсталира сам себе си (би спрял по средата) – само от Windows.
        if (Views.UninstallHelpers.IsSelf(r.Program))
        {
            MessageBox.Show(this, Loc.Instance["Prog_SelfUninstall"], AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var others = _rows.Where(x => x != r).Select(x => x.Program.InstallLocation).Where(d => d.Length > 3).ToList();
        var win = new Views.UninstallWindow(r.Program, r.IsRunning, others) { Owner = this };
        win.ShowDialog();
        if (win.Changed) await LoadProgramsAsync();
    }

    /// <summary>Преглед „на сухо“ за програмите → почистване → новото състояние на редовете.</summary>
    private async void CleanPrograms(List<ProgramRow> rows)
    {
        var items = rows.SelectMany(r => r.SelectedTraces().Select(t => (r.Name, t))).ToList();
        if (items.Count == 0)
        {
            MessageBox.Show(this, Loc.Instance["Prog_NothingToClean"], AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var ctx = TraceContext.ForAll();
        var win = new Views.CleanPreviewWindow(items.Select(x => (x.Name, x.t)), ctx) { Owner = this };
        if (win.ShowDialog() != true) return;
        // След почистването – търсене отново само за тези програми.
        var scanner = new ProgramDataScanner();
        var known = new MaxaWipe.Cleanup.Known.KnownFinder(MaxaWipe.Cleanup.Known.KnownDb.Load());
        foreach (var r in rows)
        {
            var p = r.Program;
            var found = await Task.Run(() =>
            {
                var f = scanner.Find(new ProgramRef(p.Name, p.Publisher, p.InstallLocation, p.PackageFamilyName), ctx, r.IsRunning);
                f.AddRange(known.Find(p.Name, ctx, r.IsRunning));
                return Exclusions.Filter(f, App.Excluded);
            });
            r.SetItems(found);
        }
        UpdateProgTotals();
    }

    // ---- Общо почистване ----

    private TraceContext? _ctx;
    private List<CategoryNode> _nodes = [];

    /// <summary>Само търсене (във фонов поток) – нищо не се трие.</summary>
    private async void DryRun_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private async Task ScanAsync()
    {
        SetBusy(true, Loc.Instance["Gen_Scanning"]);
        try
        {
            var ctx = TraceContext.ForAll();
            var s = App.Settings;
            var items = await Task.Run(() => Exclusions.Filter(
                TraceCleaner.ForGeneralCleanup(InstalledProgramFolders, TimeSpan.FromHours(s.TempMinAgeHours),
                    s.UnknownMinSizeMb * 1024L * 1024L).Plan(ctx), App.Excluded));
            _ctx = ctx;
            _nodes = items.Where(i => !i.ReportOnly)
                .GroupBy(i => i.Category)
                .OrderBy(g => CategoryTexts.Order(g.Key)).ThenBy(g => g.Key)
                .Select(g => new CategoryNode(g.Key, g.OrderByDescending(i => i.Size).ThenBy(i => i.Detail)))
                .ToList();
            foreach (var n in _nodes) n.SelectionChanged += UpdateTotals;
            GenTree.ItemsSource = _nodes;
            GenEmpty.Visibility = _nodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_nodes.Count == 0) GenEmpty.Text = Loc.Instance["Gen_NothingFound"];
            GenStatus.Text = Loc.Instance.Format("Gen_Found", items.Count(i => !i.ReportOnly), Format.Size(items.Sum(i => i.Size)));
        }
        finally { SetBusy(false, null); UpdateTotals(); }
    }

    /// <summary>
    /// Стъпка 8: папките на инсталираните програми (от регистъра) – техният кеш е в „Програми“, затова
    /// търсачът на непознати кешове не ги показва. Store приложенията са в Packages – там той не влиза.
    /// </summary>
    private static IEnumerable<string> InstalledProgramFolders()
    {
        using var m64 = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
        using var m32 = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32);
        using var cu = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Registry64);
        var programs = InstalledPrograms.ReadRegistry([(m64, InstalledPrograms.UninstallPath, ProgramSource.Machine64),
            (m32, InstalledPrograms.UninstallPath, ProgramSource.Machine32), (cu, InstalledPrograms.UninstallPath, ProgramSource.User)]);
        var scanner = new ProgramDataScanner();
        return programs.SelectMany(p => scanner.ProgramFolders(new ProgramRef(p.Name, p.Publisher, p.InstallLocation))).ToList();
    }

    private List<TraceItem> Selected() =>
        _nodes.SelectMany(n => n.Items).Where(i => i.IsChecked).Select(i => i.Trace).ToList();

    private void UpdateTotals()
    {
        var sel = Selected();
        GenTotals.Text = _nodes.Count == 0 ? "" : Loc.Instance.Format("Gen_Selected", sel.Count, Format.Size(sel.Sum(i => i.Size)));
        CleanButton.IsEnabled = sel.Count > 0 && DryRunButton.IsEnabled;
    }

    /// <summary>Маха САМО отметнатото, след потвърждение. После търси отново.</summary>
    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected();
        if (sel.Count == 0 || _ctx == null) return;
        if (MessageBox.Show(this, Loc.Instance.Format("Gen_Confirm", sel.Count, Format.Size(sel.Sum(i => i.Size))),
                AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        // Стъпка 7: паролите на Windows – второ, червено потвърждение със списъка (⚠ – изкарва от акаунт).
        var creds = sel.Select(i => i.Tag).OfType<CredentialInfo>().ToList();
        if (creds.Count > 0)
        {
            var lines = creds.Take(20).Select(c => (c.Critical ? "⚠ " : "• ") + c.Target).ToList();
            if (creds.Count > 20) lines.Add("… +" + (creds.Count - 20));
            var text = Loc.Instance.Format("Cred_Confirm", creds.Count, string.Join("\n", lines));
            if (creds.Any(c => c.Critical)) text += "\n\n" + Loc.Instance["Cred_ConfirmCritical"];
            if (MessageBox.Show(this, text, AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Stop, MessageBoxResult.No)
                != MessageBoxResult.Yes) return;
        }

        _ctx.Secure = SecureBox.IsChecked == true; // чете се в момента на почистването
        SetBusy(true, Loc.Instance["Gen_Cleaning"]);
        CleanupResult r;
        try { r = await Task.Run(() => TraceCleaner.Execute(sel)); }
        finally { SetBusy(false, null); }

        MessageBox.Show(this, Views.CleanPreviewWindow.Summary(r), AppInfo.Name, MessageBoxButton.OK,
            r.Failed.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        await ScanAsync();
    }

    /// <summary>
    /// Вграденият в Windows архив на паролите (credwiz): потребителят сам прави шифровано копие с негова
    /// парола. MaxaWipe не прави копие – това би значело да изнесе паролите.
    /// </summary>
    private void CredBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "credwiz.exe");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SetBusy(bool busy, string? text)
    {
        DryRunButton.IsEnabled = !busy;
        CleanButton.IsEnabled = !busy && Selected().Count > 0;
        GenTree.IsEnabled = !busy;
        Cursor = busy ? System.Windows.Input.Cursors.Wait : null;
        if (text != null) { GenStatus.Text = text; GenEmpty.Visibility = Visibility.Collapsed; }
    }

    private void UpdateStatus()
    {
        var admin = App.IsAdmin ? "" : "  ·  " + Loc.Instance["Msg_NotAdmin"];
        StatusText.Text = $"{AppInfo.Name} {AppInfo.VersionText} {AppInfo.Signature}{admin}";
    }

    /// <summary>Смяна на езика без рестарт (по-късно и от „Настройки“).</summary>
    private void Language_Click(object sender, RoutedEventArgs e)
    {
        bool toEnglish = Loc.Instance.Culture.TwoLetterISOLanguageName == "bg";
        Loc.Instance.Culture = toEnglish ? Loc.English : Loc.Bulgarian;
        App.Settings.Language = toEnglish ? "en" : "bg";
        App.TrySave();
    }

    private void Help_Click(object sender, RoutedEventArgs e) => new Views.HelpWindow { Owner = this }.ShowDialog();

    /// <summary>Стъпка 9: „Настройки“. При промяна на праговете/изключенията – общото почистване се търси наново.</summary>
    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var w = new Views.SettingsWindow { Owner = this };
        if (w.ShowDialog() != true) return;
        SecureBox.IsChecked = App.Settings.SecureByDefault;
        if (w.CleanupChanged && _nodes.Count > 0) await ScanAsync();
    }
}
