using MaxaWipe.Core.Uninstall;
using Microsoft.Win32;
using Xunit.Abstractions;

namespace MaxaWipe.Tests;

/// <summary>
/// ИСТИНСКА точка за възстановяване на Windows – пуска се САМО ръчно, с админ права и с разрешение на Оги:
/// $env:MAXAWIPE_LIVE_RP='1'; dotnet test --filter Category=LiveRestorePoint
/// Без променливата тестът нищо не прави (за да не се правят точки при обикновените тестове).
/// </summary>
[Trait("Category", "LiveRestorePoint")]
public class RestorePointLiveTests(ITestOutputHelper log)
{
    private const string SrKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";

    private static object? Frequency()
    {
        using var lm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var k = lm.OpenSubKey(SrKey);
        return k?.GetValue("SystemRestorePointCreationFrequency");
    }

    [Fact]
    public void CreateRealRestorePoint_AndRestoreFrequency()
    {
        if (Environment.GetEnvironmentVariable("MAXAWIPE_LIVE_RP") != "1") { log.WriteLine("ПРОПУСНАТ (няма MAXAWIPE_LIVE_RP=1)."); return; }
        var before = Frequency();
        log.WriteLine($"Ограничение преди: {before ?? "(няма стойност – Windows ползва 24 ч)"}");
        var rp = new RestorePoint();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = rp.Begin("MaxaWipe – проба на точка за възстановяване");
        log.WriteLine($"Резултат: {r}, код {rp.LastStatus}, номер {rp.LastSequence}, {sw.ElapsedMilliseconds} ms");
        rp.End();
        var after = Frequency();
        log.WriteLine($"Ограничение след: {after ?? "(няма стойност – Windows ползва 24 ч)"}");
        Assert.Equal(before, after); // върнато точно както е било
        Assert.Equal(RestorePointResult.Created, r);
    }
}
