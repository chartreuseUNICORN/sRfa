namespace sRvt.Explorer;

/// <param name="Class">The class name; the empty text for the objects that have none.</param>
/// <param name="Total">How many objects of the class match.</param>
/// <param name="Rows">The best of them. Empty when the rows of other classes used up the limit.</param>
internal sealed record SearchGroup(string Class, int Total, IReadOnlyList<ObjectRow> Rows);

/// <param name="Total">How many objects match, also those without a row.</param>
/// <param name="Groups">Every class with a match, that of the best row first.</param>
internal sealed record SearchResult(int Total, IReadOnlyList<SearchGroup> Groups);

/// <summary>Finds objects by name and element id as someone types, the likeliest first.</summary>
internal static class ObjectSearch
{
    private const string Namespace = "Autodesk.Revit.DB.";

    /// <summary>A shorter word is a subsequence of nearly every name.</summary>
    private const int ShortestFuzzy = 3;

    /// <summary>How well a word matches, best first.</summary>
    private enum Match { Id, IdStart, Name, NameStart, InName, Elsewhere, Fuzzy }

    /// <param name="rows">In the order that equally good matches keep.</param>
    /// <param name="text">Words that must all match. Without any, every object does.</param>
    /// <param name="stubs">Whether to look at stubs too.</param>
    /// <param name="limit">The most rows to give, over all classes.</param>
    public static SearchResult Find(IEnumerable<ObjectRow> rows, string text, bool stubs, int limit)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var found = new List<(ObjectRow Row, int Rank)>();
        foreach (var row in rows)
        {
            if ((stubs || !row.Stub) && Rank(row, words) is { } rank)
                found.Add((row, rank));
        }

        // Both keep the order of what is equal: rows that of the list, and classes that of their best row.
        var left = limit;
        var best = found.OrderBy(f => f.Rank).Select(f => (f.Row, Shown: left-- > 0)).ToList();
        var groups = best.GroupBy(f => f.Row.Class ?? "", StringComparer.Ordinal)
            .Select(g => new SearchGroup(g.Key, g.Count(), g.Where(f => f.Shown).Select(f => f.Row).ToList())).ToList();
        return new SearchResult(found.Count, groups);
    }

    /// <summary>How well an object matches the words together, 0 for the best. Null when one of them does not match.</summary>
    internal static int? Rank(ObjectRow row, IReadOnlyList<string> words)
    {
        var sum = 0;
        foreach (var word in words)
        {
            if (Of(row, word) is not { } match)
                return null;
            sum += (int)match;
        }

        // "Basic Wall" is the whole of a name, though each of its words is only a part.
        return words.Count > 1 && InName(row.Name, string.Join(' ', words)) is { } whole ? Math.Min(sum, (int)whole * words.Count) : sum;
    }

    private static Match? Of(ObjectRow row, string word)
    {
        if (row.ElementId is { } id && char.IsAsciiDigit(word[0]))
        {
            Span<char> digits = stackalloc char[20];
            id.TryFormat(digits, out var length);
            if (digits[..length].StartsWith(word.AsSpan()))
                return length == word.Length ? Match.Id : Match.IdStart;
        }

        if (InName(row.Name, word) is { } match)
            return match;
        if (Has(Short(row.Class), word) || Has(row.Category, word) || Has(row.Key, word))
            return Match.Elsewhere;
        return word.Length >= ShortestFuzzy && IsSubsequence(word, row.Name) ? Match.Fuzzy : null;
    }

    private static Match? InName(string? name, string text) => name?.IndexOf(text, StringComparison.OrdinalIgnoreCase) switch
    {
        null or < 0 => null,
        0 => name.Length == text.Length ? Match.Name : Match.NameStart,
        _ => Match.InName
    };

    /// <summary>Without the namespace that nearly every class has, or "revit" would find everything.</summary>
    private static string? Short(string? name) =>
        name?.StartsWith(Namespace, StringComparison.Ordinal) == true ? name[Namespace.Length..] : name;

    private static bool Has(string? text, string word) => text?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Whether the letters of the word are all in the name in that order, with anything between them.</summary>
    private static bool IsSubsequence(string word, string? name)
    {
        var next = 0;
        foreach (var letter in name ?? "")
        {
            if (char.ToUpperInvariant(letter) == char.ToUpperInvariant(word[next]) && ++next == word.Length)
                return true;
        }

        return false;
    }
}
