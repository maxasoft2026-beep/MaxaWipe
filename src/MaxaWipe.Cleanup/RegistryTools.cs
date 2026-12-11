using System.Text;
using Microsoft.Win32;

namespace MaxaWipe.Cleanup;

/// <summary>Помощни функции за регистъра и двоичните записи на Explorer.</summary>
internal static class RegistryTools
{
    /// <summary>
    /// Shell item на диск в двоичен запис (PIDL): тип 0x2F, после ASCII „X:\“.
    /// Така Explorer пази буквите в диалозите и в shellbags.
    /// </summary>
    public static bool ContainsDriveItem(byte[] data, TraceContext ctx)
    {
        for (int i = 0; i + 3 < data.Length; i++)
        {
            if (data[i] == 0x2F && data[i + 2] == ':' && data[i + 3] == '\\')
            {
                char c = char.ToUpperInvariant((char)data[i + 1]);
                if (ctx.MatchesDrive(c)) return true; // MaxaWipe: беше ctx.Letters.Contains(c)
            }
        }
        return false;
    }

    /// <summary>
    /// Пътят „X:\…“ като UTF-16 текст вътре в двоичните данни.
    /// MaxaWipe: в режим „по папка“ търси целия път на папката (точно съвпадение, без значение на главни/малки).
    /// </summary>
    public static bool ContainsUnicodePath(byte[] data, TraceContext ctx)
    {
        if (ctx.Mode == TraceMode.Folders)
        {
            var texts = UnicodeTexts(data);
            return ctx.Folders.Any(f => texts.Any(t => ContainsPathUnder(t, f)));
        }
        for (int i = 0; i + 5 < data.Length; i += 2)
        {
            if (data[i + 1] == 0 && data[i + 2] == ':' && data[i + 3] == 0 && data[i + 4] == '\\' && data[i + 5] == 0)
            {
                char c = char.ToUpperInvariant((char)data[i]);
                if (ctx.MatchesDrive(c)) return true; // MaxaWipe: беше ctx.Letters.Contains(c)
            }
        }
        return false;
    }

    /// <summary>Текстът съдържа пътя на папката, последван от „\“, край или нула (не „D:\Лични2“ за „D:\Лични“).</summary>
    internal static bool ContainsPathUnder(string text, string folder)
    {
        for (int at = text.IndexOf(folder, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = text.IndexOf(folder, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            int end = at + folder.Length;
            if (folder.EndsWith('\\') || end == text.Length || text[end] is '\\' or '\0' or '"') return true;
        }
        return false;
    }

    /// <summary>
    /// MaxaWipe, режим „по папка“: в двоичните записи на Explorer (PIDL) няма пълен път, а отделни
    /// имена на папки. Съвпадение = дискът на папката + всички имена от пътя (в UTF-16). Приблизително.
    /// </summary>
    public static bool ContainsFolderNames(byte[] data, TraceContext ctx)
    {
        if (ctx.Mode != TraceMode.Folders) return false;
        var texts = UnicodeTexts(data);
        foreach (var f in ctx.Folders)
        {
            var parts = f[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (!HasDriveItem(data, f[0])) continue;
            if (parts.Length == 0) return true; // папката е цял диск („D:\“)
            // Всяко име – цяло (следвано от нула), на четно или нечетно отместване.
            if (parts.All(p => texts.Any(t => t.Contains(p + "\0", StringComparison.OrdinalIgnoreCase)))) return true;
        }
        return false;
    }

    /// <summary>Данните като UTF-16 текст от четно и от нечетно отместване (в PIDL текстът не е подравнен).</summary>
    internal static string[] UnicodeTexts(byte[] data) =>
    [
        Encoding.Unicode.GetString(data, 0, data.Length & ~1),
        data.Length > 1 ? Encoding.Unicode.GetString(data, 1, (data.Length - 1) & ~1) : "",
    ];

    private static bool HasDriveItem(byte[] data, char letter)
    {
        letter = char.ToUpperInvariant(letter);
        for (int i = 0; i + 3 < data.Length; i++)
            if (data[i] == 0x2F && char.ToUpperInvariant((char)data[i + 1]) == letter && data[i + 2] == ':' && data[i + 3] == '\\')
                return true;
        return false;
    }

    public static bool ContainsUnicode(byte[] data, string text)
    {
        var needle = Encoding.Unicode.GetBytes(text);
        return data.AsSpan().IndexOf(needle) >= 0;
    }

    /// <summary>
    /// Маха номерирана стойност от MRU ключ и я маха и от реда в MRUListEx (масив от uint, завършва с 0xFFFFFFFF).
    /// </summary>
    public static void RemoveMruValue(RegistryKey parentRoot, string keyPath, string valueName)
    {
        using var k = parentRoot.OpenSubKey(keyPath, writable: true);
        if (k == null) return;
        k.DeleteValue(valueName, throwOnMissingValue: false);
        if (uint.TryParse(valueName, out uint idx) && k.GetValue("MRUListEx") is byte[] list)
            k.SetValue("MRUListEx", WithoutIndex(list, idx), RegistryValueKind.Binary);
        if (valueName.Length == 1 && k.GetValue("MRUList") is string order) // RunMRU: букви a, b, c ...
            k.SetValue("MRUList", order.Replace(valueName, ""), RegistryValueKind.String);
    }

    public static byte[] WithoutIndex(byte[] mruListEx, uint idx)
    {
        var res = new List<byte>(mruListEx.Length);
        for (int i = 0; i + 3 < mruListEx.Length; i += 4)
        {
            uint v = BitConverter.ToUInt32(mruListEx, i);
            if (v == idx) continue;
            res.AddRange(BitConverter.GetBytes(v));
        }
        return res.ToArray();
    }
}
