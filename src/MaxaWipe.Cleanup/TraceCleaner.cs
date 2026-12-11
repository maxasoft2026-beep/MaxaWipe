namespace MaxaWipe.Cleanup;

/// <summary>
/// Почистване на следите от контейнерите в Windows. Работи на два етапа:
/// <see cref="Plan"/> – само намира и връща списък („на сухо“, нищо не се пипа);
/// <see cref="Execute"/> – маха точно намереното. Пипат се САМО записи, които сочат буквите
/// на контейнерите (или са на драйвера на VeraCrypt); всичко останало остава.
/// </summary>
public sealed class TraceCleaner(IEnumerable<ITraceSource> sources)
{
    /// <summary>Всички източници за истинския Windows.</summary>
    public static TraceCleaner ForWindows() => new(
    [
        new OfficeMruSource(),
        new RecentLinksSource(),
        new ExplorerMruSource(),
        new DialogMruSource(),
        new ShellbagsSource(),
        new JumpListSource(),
        new PrefetchSource(),
        new MountPointsSource(),
    ]);

    /// <summary>
    /// MaxaWipe: общото почистване (ниво 1) – всички източници на ForWindows + временни файлове,
    /// кеш на миниатюрите и иконите, отчети за сривове, кошче. Новите източници работят само в режим „всичко“.
    /// </summary>
    /// <param name="programFolders">Стъпка 8: папките на инсталираните програми (те са в „Програми“ – тук не се дублират).</param>
    /// <param name="tempMinAge">Стъпка 9 (настройка): от каква възраст временните файлове са отметнати (по подразбиране 24 ч).</param>
    /// <param name="unknownMinSize">Стъпка 9 (настройка): най-малкият показван непознат кеш (по подразбиране 1 МБ).</param>
    public static TraceCleaner ForGeneralCleanup(Func<IEnumerable<string>>? programFolders = null,
        TimeSpan? tempMinAge = null, long unknownMinSize = UnknownCacheSource.DefaultMinSize) => new(
    [
        new OfficeMruSource(),
        new RecentLinksSource(),
        new ExplorerMruSource(),
        new DialogMruSource(),
        new ShellbagsSource(),
        new JumpListSource(),
        new PrefetchSource(),
        new MountPointsSource(),
        new TempFilesSource(minAge: tempMinAge),
        new ThumbnailCacheSource(),
        new CrashReportsSource(),
        new RecycleBinSource(),
        new Known.KnownGeneralSource(), // стъпка 6: кешът на браузърите, Paint/WordPad
        new CredentialsSource(),        // стъпка 7: запазените пароли на Windows (всички без отметка)
        new UnknownCacheSource(covered: () =>   // стъпка 8: непознати кешове (всички без отметка)
            UnknownCacheSource.KnownCovered(Known.KnownDb.Load()).Concat(programFolders?.Invoke() ?? []), minSize: unknownMinSize),
    ]);

    /// <summary>Само търсене – нищо не се променя.</summary>
    public IReadOnlyList<TraceItem> Plan(TraceContext ctx)
    {
        var list = new List<TraceItem>();
        foreach (var s in sources)
        {
            try { list.AddRange(s.Find(ctx)); }
            catch (UnauthorizedAccessException) { /* без права за този източник – пропуска се */ }
            catch (System.Security.SecurityException) { }
            catch (IOException) { }
        }
        return list;
    }

    /// <summary>Маха намерените следи. Грешка при една следа не спира останалите.</summary>
    public static CleanupResult Execute(IEnumerable<TraceItem> items)
    {
        int ok = 0, pending = 0;
        long freed = 0;
        var failed = new List<(TraceItem, string)>();
        foreach (var t in items)
        {
            if (t.ReportOnly) continue;
            try { t.Remove(); ok++; freed += t.Size; }
            catch (PendingRebootException) { pending++; }   // MaxaWipe: заето – ще се махне при рестарт
            catch (Exception ex) { failed.Add((t, ex.Message)); }
        }
        return new CleanupResult(ok, failed) { PendingReboot = pending, FreedBytes = freed };
    }

    /// <summary>Намира и маха наведнъж.</summary>
    public CleanupResult Clean(TraceContext ctx) => Execute(Plan(ctx));
}
