using System.Runtime.InteropServices;

namespace MaxaWipe.Cleanup;

/// <summary>
/// Функциите на Windows за Jump Lists: четене на „последни/чести“ за дадена програма (AppID)
/// и махане на един запис – без да се пипат останалите.
/// </summary>
internal static class JumpListNative
{
    private enum AppDocListType { Recent = 0, Frequent = 1 }
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

    [ComImport, Guid("3c594f9f-9f30-47a1-979a-c9e83d3d0a06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationDocumentLists
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        [PreserveSig] int GetList(AppDocListType type, uint itemsDesired, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
    }

    [ComImport, Guid("12337d35-94c6-48a0-bce7-6a9c69d4d600"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationDestinations
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        [PreserveSig] int RemoveDestination([MarshalAs(UnmanagedType.IUnknown)] object punk);
        void RemoveAllDestinations();
    }

    [ComImport, Guid("92CA9DCD-5622-4bba-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        void GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
    }

    private static readonly Guid ClsidDocLists = new("86bec222-30f2-47e0-9f25-60d11cd75c28");
    private static readonly Guid ClsidDestinations = new("86c14003-4d6b-4ef3-a7b4-0506663b2e68");
    private static Guid IidObjectArray = new("92CA9DCD-5622-4bba-A805-5E9F541BD8C9");
    private static Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    public const string PinnedMessage = "закачен в „Бърз достъп“ / Jump List – не се маха (откачете го ръчно, ако искате)";

    private static T Create<T>(Guid clsid) => (T)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, throwOnError: true)!)!;

    /// <summary>Записите (последни + чести) на програмата: път и самият обект на Windows.</summary>
    public static List<(string Path, object Item)> List(string appId)
    {
        var res = new List<(string, object)>();
        try
        {
            var lists = Create<IApplicationDocumentLists>(ClsidDocLists);
            lists.SetAppID(appId);
            foreach (var type in new[] { AppDocListType.Recent, AppDocListType.Frequent })
            {
                if (lists.GetList(type, 0, ref IidObjectArray, out var arrObj) != 0) continue;
                var arr = (IObjectArray)arrObj;
                arr.GetCount(out uint n);
                for (uint i = 0; i < n; i++)
                {
                    if (arr.GetAt(i, ref IidShellItem, out var o) != 0) continue;
                    if (((IShellItem)o).GetDisplayName(SIGDN_DESKTOPABSOLUTEPARSING, out var p) != 0) continue;
                    var path = Marshal.PtrToStringUni(p) ?? "";
                    Marshal.FreeCoTaskMem(p);
                    res.Add((path, o));
                }
            }
        }
        catch (COMException) { }
        catch (InvalidCastException) { }
        return res;
    }

    /// <summary>Маха записа с този път от Jump List-а на програмата (и от „последни“, и от „чести“).</summary>
    public static void Remove(string appId, string path)
    {
        var dest = Create<IApplicationDestinations>(ClsidDestinations);
        dest.SetAppID(appId);
        foreach (var (p, item) in List(appId))
            if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase))
            {
                int hr = dest.RemoveDestination(item);
                // MaxaWipe: ERROR_NOT_FOUND = закачен (pinned) елемент – Windows не го маха оттук (открито в Sandbox).
                if (hr == unchecked((int)0x80070490)) throw new InvalidOperationException(PinnedMessage);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            }
    }
}
