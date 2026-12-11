using MaxaWipe.Core.Programs;

namespace MaxaWipe.Core.Uninstall;

/// <summary>Състоянието на програма в опашката.</summary>
public enum BatchState { Waiting, Running, Removed, NeedsForce, Skipped, Failed }

/// <summary>Една програма в опашката.</summary>
public sealed class BatchItem(InstalledProgram program)
{
    public InstalledProgram Program { get; } = program;
    public BatchState State { get; set; } = BatchState.Waiting;
    public bool Silent { get; set; }
    public bool Reboot { get; set; }
    /// <summary>Защо е NeedsForce: няма деинсталатор / не тръгна / програмата остана.</summary>
    public UninstallerOutcome? Outcome { get; set; }
}

/// <summary>
/// MaxaWipe (стъпка 5): опашка за групово деинсталиране – една след друга. Грешка при една програма не спира
/// останалите (тя става NeedsForce – накрая се пита веднъж за всички). „Отказ“ спира СЛЕД текущата програма
/// (работещ деинсталатор не се прекъсва). Деинсталаторът се подменя в тестовете.
/// </summary>
public sealed class BatchQueue(IEnumerable<InstalledProgram> programs,
    Func<InstalledProgram, CancellationToken, bool, Task<UninstallRun>>? runner = null)
{
    private readonly Func<InstalledProgram, CancellationToken, bool, Task<UninstallRun>> _run = runner ?? UninstallerRunner.RunExAsync;

    public List<BatchItem> Items { get; } = programs.Select(p => new BatchItem(p)).ToList();

    private volatile bool _cancel;
    /// <summary>„Отказ“ – останалите стават Skipped, текущата довършва.</summary>
    public void Cancel() => _cancel = true;
    public bool Cancelled => _cancel;

    /// <summary>Сменено е състоянието на програма (за прозореца).</summary>
    public event Action<BatchItem>? Changed;

    /// <param name="silent">Тихо, където може.</param>
    /// <param name="done">Бутонът „Деинсталаторът приключи“ – за текущата програма (дава се нов за всяка).</param>
    public async Task RunAsync(bool silent, Func<CancellationToken> done)
    {
        foreach (var it in Items)
        {
            if (_cancel) { it.State = BatchState.Skipped; Changed?.Invoke(it); continue; }
            it.State = BatchState.Running;
            Changed?.Invoke(it);
            UninstallRun r;
            try { r = await _run(it.Program, done(), silent); }
            catch (Exception) { r = new UninstallRun(UninstallerOutcome.StartFailed, false, false); }
            it.Silent = r.Silent;
            it.Reboot = r.Reboot;
            it.Outcome = r.Outcome;
            it.State = r.Outcome == UninstallerOutcome.Removed ? BatchState.Removed : BatchState.NeedsForce;
            Changed?.Invoke(it);
        }
    }

    public IEnumerable<BatchItem> NeedForce => Items.Where(i => i.State == BatchState.NeedsForce);
    public IEnumerable<BatchItem> Removed => Items.Where(i => i.State == BatchState.Removed);
}
