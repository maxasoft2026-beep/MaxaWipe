namespace MaxaWipe.Cleanup;

/// <summary>
/// Почистване на следите в Windows. Кодът идва от MaxaVault.Cleanup (MaxaVault v1.0.0) и се
/// разширява с режими „всичко“, „по буква на диск“ и „по папка“ (TraceContext.Mode) – стъпка 1 (v0.2.0).
/// Поправките в общия код се отбелязват в docs\BELEZHKA_dokade_sam.md, за да се пренесат и в MaxaVault.
/// </summary>
public static class CleanupInfo
{
    public const string ModuleName = "MaxaWipe.Cleanup";
    public const string SourceOfSharedCode = "MaxaVault.Cleanup v1.0.0";
}
