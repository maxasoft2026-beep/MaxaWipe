using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MaxaWipe.Core.Uninstall;

/// <summary>Резултат от опита за точка за възстановяване.</summary>
public enum RestorePointResult { Created, Disabled, Failed }

/// <summary>
/// Точка за възстановяване на Windows преди деинсталиране (SRSetRestorePoint от srclient.dll – без външни пакети).
/// Windows по подразбиране прави най-много една точка на 24 часа (SystemRestorePointCreationFrequency).
/// Ограничението се сваля ВРЕМЕННО и после се връща точно както е било (стойността или липсата ѝ).
/// Ако възстановяването на системата е изключено – НЕ се включва (връща Disabled; потребителят решава).
/// </summary>
public sealed class RestorePoint(RegistryKey? machineRoot = null,
    string srKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore")
{
    private const string FrequencyValue = "SystemRestorePointCreationFrequency";
    private readonly RegistryKey _machine = machineRoot ?? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
    private long _sequence;

    /// <summary>Последната грешка от Windows (за съобщението).</summary>
    public int LastStatus { get; private set; }

    /// <summary>Номерът на точката, който върна Windows (за проверка).</summary>
    public long LastSequence { get; private set; }

    /// <summary>Започва точката (BEGIN_SYSTEM_CHANGE). След деинсталирането – <see cref="End"/>.</summary>
    public RestorePointResult Begin(string description)
    {
        object? before = null;
        bool existed;
        using (var k = _machine.OpenSubKey(srKeyPath))
        {
            existed = k?.GetValue(FrequencyValue) != null;
            before = k?.GetValue(FrequencyValue);
        }
        try
        {
            SetFrequency(0);
            var info = new RESTOREPOINTINFO
            {
                dwEventType = 100,      // BEGIN_SYSTEM_CHANGE
                dwRestorePtType = 1,    // APPLICATION_UNINSTALL
                llSequenceNumber = 0,
                szDescription = description.Length > 250 ? description[..250] : description,
            };
            bool ok = SRSetRestorePointW(ref info, out var status);
            LastStatus = status.nStatus;
            LastSequence = status.llSequenceNumber;
            if (ok) { _sequence = status.llSequenceNumber; return RestorePointResult.Created; }
            return status.nStatus == 1058 /* ERROR_SERVICE_DISABLED */ ? RestorePointResult.Disabled : RestorePointResult.Failed;
        }
        catch (DllNotFoundException) { return RestorePointResult.Disabled; } // напр. Windows Sandbox
        catch (EntryPointNotFoundException) { return RestorePointResult.Disabled; }
        finally
        {
            // Връщане точно както е било.
            try
            {
                using var w = _machine.OpenSubKey(srKeyPath, writable: true);
                if (w != null)
                {
                    if (existed && before != null) w.SetValue(FrequencyValue, before, RegistryValueKind.DWord);
                    else w.DeleteValue(FrequencyValue, throwOnMissingValue: false);
                }
            }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Завършва точката (END_SYSTEM_CHANGE). Без нея Windows я пази като незавършена промяна.</summary>
    public void End()
    {
        if (_sequence == 0) return;
        var info = new RESTOREPOINTINFO { dwEventType = 101, dwRestorePtType = 1, llSequenceNumber = _sequence, szDescription = "" };
        try { SRSetRestorePointW(ref info, out _); } catch { }
        _sequence = 0;
    }

    private void SetFrequency(int minutes)
    {
        try
        {
            using var w = _machine.CreateSubKey(srKeyPath, writable: true);
            w.SetValue(FrequencyValue, minutes, RegistryValueKind.DWord);
        }
        catch (UnauthorizedAccessException) { }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    private struct RESTOREPOINTINFO
    {
        public int dwEventType;
        public int dwRestorePtType;
        public long llSequenceNumber;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szDescription;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct STATEMGRSTATUS { public int nStatus; public long llSequenceNumber; }

    [DllImport("srclient.dll", CharSet = CharSet.Unicode)]
    private static extern bool SRSetRestorePointW(ref RESTOREPOINTINFO info, out STATEMGRSTATUS status);
}
