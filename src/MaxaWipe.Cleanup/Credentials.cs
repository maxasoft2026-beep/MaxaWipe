using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MaxaWipe.Cleanup;

// MaxaWipe (стъпка 7): запазените пароли на Windows (Credential Manager / Диспечер на идентификационни данни).
// САМИТЕ ПАРОЛИ НИКОГА НЕ СЕ ЧЕТАТ: от всеки запис се взимат само името (за какво е), потребителят,
// видът и датата. Изтриването е по име + вид (CredDeleteW). Всичко е без отметка – изборът е ръчен.
// „Уеб идентификационни данни“ (Web Credentials vault) не влизат – друго хранилище без официален достъп.

/// <summary>Вид на записа (CRED_TYPE_*).</summary>
public enum CredentialKind
{
    Generic = 1,
    DomainPassword = 2,
    DomainCertificate = 3,
    DomainVisiblePassword = 4,
    GenericCertificate = 5,
    DomainExtended = 6,
}

/// <summary>Един запис – БЕЗ паролата.</summary>
public sealed record CredentialInfo(string Target, string? User, CredentialKind Kind, int Persist, DateTime LastWritten)
{
    /// <summary>
    /// Изтриването ще изкара потребителя от акаунт (Microsoft акаунт, OneDrive, Office, Teams, Xbox ...).
    /// Показва се с ⚠ и обяснение.
    /// </summary>
    public bool Critical => CredentialsSource.IsCritical(Target);
}

/// <summary>Хранилището на записите (истинското е <see cref="WindowsCredentialStore"/>; в тестовете – подменено).</summary>
public interface ICredentialStore
{
    IReadOnlyList<CredentialInfo> List();
    void Delete(string target, CredentialKind kind);
}

/// <summary>Credential Manager на ТЕКУЩИЯ потребител (на процеса – при издигане като друг администратор е неговият).</summary>
public sealed class WindowsCredentialStore : ICredentialStore
{
    public IReadOnlyList<CredentialInfo> List()
    {
        var list = new List<CredentialInfo>();
        if (!CredEnumerateW(null, 0, out int count, out IntPtr arr))
        {
            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_NOT_FOUND) return list;
            throw new Win32Exception(err);
        }
        try
        {
            for (int i = 0; i < count; i++)
            {
                var p = Marshal.ReadIntPtr(arr, i * IntPtr.Size);
                // Само полетата с име, потребител, вид и дата. CredentialBlob (паролата) не се копира.
                var c = Marshal.PtrToStructure<CREDENTIAL>(p);
                var target = Marshal.PtrToStringUni(c.TargetName) ?? "";
                if (target.Length == 0) continue;
                long ft = ((long)(uint)c.LastWrittenHigh << 32) | (uint)c.LastWrittenLow;
                DateTime when;
                try { when = DateTime.FromFileTime(ft); } catch (ArgumentOutOfRangeException) { when = DateTime.MinValue; }
                list.Add(new CredentialInfo(target, Marshal.PtrToStringUni(c.UserName), (CredentialKind)c.Type, c.Persist, when));
            }
        }
        finally { CredFree(arr); }
        return list;
    }

    public void Delete(string target, CredentialKind kind)
    {
        if (CredDeleteW(target, (int)kind, 0)) return;
        int err = Marshal.GetLastWin32Error();
        if (err == ERROR_NOT_FOUND) return; // вече го няма
        throw new Win32Exception(err);
    }

    private const int ERROR_NOT_FOUND = 1168;

    [StructLayout(LayoutKind.Sequential)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public int LastWrittenLow;
        public int LastWrittenHigh;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob; // НЕ се чете
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredEnumerateW(string? filter, int flags, out int count, out IntPtr credentials);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}

/// <summary>Източник за общото почистване: по един елемент за всеки запис, всички БЕЗ отметка.</summary>
public sealed class CredentialsSource(ICredentialStore? store = null) : ITraceSource
{
    public const string Category = "Запазени пароли на Windows";

    private readonly ICredentialStore _store = store ?? new WindowsCredentialStore();

    /// <summary>Частите от имената на записи, чието изтриване изкарва от акаунт.</summary>
    private static readonly string[] CriticalMarks =
    [
        "MicrosoftAccount:", "WindowsLive:", "virtualapp/didlogical", "SSO_POP_", "MicrosoftOffice", "Microsoft_OC",
        "OneDrive", "msteams", "AzureAD", "Microsoft.AAD", "ADAL", "MSAL", "XblGrts", "Xbl|", "Xbox", "WindowsHello",
    ];

    public static bool IsCritical(string target) =>
        CriticalMarks.Any(m => target.Contains(m, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<TraceItem> Find(TraceContext ctx)
    {
        var items = new List<TraceItem>();
        if (ctx.Mode != TraceMode.All) return items;
        foreach (var c in _store.List())
        {
            var cred = c;
            items.Add(new TraceItem(Category, KindName(c.Kind), c.Target, () => _store.Delete(cred.Target, cred.Kind))
            {
                Recommended = false, // паролите – само ръчно
                Tag = c,
            });
        }
        return items;
    }

    /// <summary>Кратко описание на вида (на български; приложението го превежда по <see cref="CredentialKind"/>).</summary>
    public static string KindName(CredentialKind k) => k switch
    {
        CredentialKind.Generic => "обща",
        CredentialKind.DomainPassword => "Windows (мрежа)",
        CredentialKind.DomainCertificate or CredentialKind.GenericCertificate => "сертификат",
        _ => "друга",
    };
}
