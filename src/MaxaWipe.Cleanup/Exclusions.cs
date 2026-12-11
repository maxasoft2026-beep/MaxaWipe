namespace MaxaWipe.Cleanup;

/// <summary>
/// MaxaWipe (стъпка 9): папки, които потребителят е изключил – нищо в тях (или самите те) не се предлага за
/// почистване. Важи за файловете и папките; записите в регистъра нямат път на диск и не се засягат.
/// </summary>
public static class Exclusions
{
    /// <summary>Пътят на диска, за който се отнася следата (или null – напр. запис в регистъра).</summary>
    public static string? PathOf(TraceItem t)
    {
        if (IsDiskPath(t.Detail)) return t.Detail;
        if (IsDiskPath(t.Location))
            return string.IsNullOrEmpty(t.Detail) || t.Detail.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                   t.Tag is UnknownCacheInfo || // непознат кеш: Location е пълният път, Detail – същият, относителен
                   t.Location.TrimEnd('\\').EndsWith("\\" + t.Detail.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                ? t.Location
                : Path.Combine(t.Location, t.Detail);
        return null;
    }

    /// <summary>Следата е в изключена папка (или е самата тя).</summary>
    public static bool IsExcluded(TraceItem t, IReadOnlyCollection<string> folders)
    {
        if (folders.Count == 0) return false;
        var p = PathOf(t);
        if (p == null) return false;
        p = Normalize(p);
        foreach (var f in folders)
        {
            var n = Normalize(f);
            if (n.Length < 3) continue; // цял диск не се приема като изключение
            if (p.Equals(n, StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith(n + "\\", StringComparison.OrdinalIgnoreCase) ||
                // Изключена папка ВЪТРЕ в предлаганата: чисти се цялата → не се предлага.
                n.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static List<TraceItem> Filter(IEnumerable<TraceItem> items, IReadOnlyCollection<string> folders) =>
        folders.Count == 0 ? items.ToList() : items.Where(i => !IsExcluded(i, folders)).ToList();

    public static List<(TraceItem Item, T Extra)> Filter<T>(IEnumerable<(TraceItem Item, T Extra)> items, IReadOnlyCollection<string> folders) =>
        folders.Count == 0 ? items.ToList() : items.Where(i => !IsExcluded(i.Item, folders)).ToList();

    private static bool IsDiskPath(string? s) =>
        !string.IsNullOrEmpty(s) && s.Length >= 3 && char.IsLetter(s[0]) && s[1] == ':' && s[2] == '\\';

    private static string Normalize(string p)
    {
        p = p.Replace('/', '\\').Trim();
        try { p = Path.GetFullPath(p); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        return p.Length > 3 ? p.TrimEnd('\\') : p;
    }
}
