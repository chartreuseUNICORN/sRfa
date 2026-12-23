using System.Text.RegularExpressions;
using sRvt.Index;

namespace sRvt.Explorer;

/// <param name="Classes">
/// The class that declares the members. Several when the capture cannot tell which of them does, the most general first.
/// </param>
/// <param name="Members">By name.</param>
internal sealed record DeclaredGroup(IReadOnlyList<string> Classes, IReadOnlyList<string> Members);

/// <summary>Which class of its line of bases each member of an object comes from.</summary>
/// <remarks>
/// A capture does not record it, so it is worked out: a class that declares a member gives it to all that derive from
/// it, so the member is put at the highest base below which every class in the capture has it. Where no other class
/// tells two bases apart, both are given. Two cases come out higher than Revit has them: a member that a class declares
/// again over that of its base, and one that every class in the capture below a base declares for itself.
/// </remarks>
internal sealed partial class ClassMembers
{
    private readonly IReadOnlyDictionary<string, TypeDef> _types;
    private readonly Dictionary<string, HashSet<string>> _members;

    /// <summary>For each type and base: the types with members that are it or derive from it.</summary>
    private readonly Dictionary<string, List<string>> _below = new(StringComparer.Ordinal);

    /// <param name="types">What the capture says of its types. Null when it says nothing.</param>
    /// <param name="members">The members of each type that was read, inherited ones too.</param>
    public ClassMembers(IReadOnlyDictionary<string, TypeDef>? types, Dictionary<string, HashSet<string>> members)
    {
        (_types, _members) = (types ?? new Dictionary<string, TypeDef>(), members);
        foreach (var type in members.Keys)
        {
            foreach (var above in Line(type))
            {
                if (!_below.TryGetValue(above, out var below))
                    _below.Add(above, below = []);
                below.Add(type);
            }
        }
    }

    /// <summary>The members of a type by the class that declares them, from the most general class to the type itself.</summary>
    /// <param name="type">The type.</param>
    /// <param name="members">Its members.</param>
    /// <param name="known">The class of members for which the capture does say it.</param>
    /// <returns>Nothing when the capture does not say what the type derives from.</returns>
    public IReadOnlyList<DeclaredGroup> Groups(string type, IEnumerable<string> members, IReadOnlyDictionary<string, string>? known = null)
    {
        var line = Line(type);
        if (line.Count == 0)
            return [];

        return members.GroupBy<string, (int Lowest, int Highest)>(m => known?.GetValueOrDefault(m) is { } by && line.IndexOf(by) is >= 0 and var at ? (at, at) : Declares(line, m)).OrderByDescending(g => g.Key.Highest).ThenByDescending(g => g.Key.Lowest)
            .Select(g => new DeclaredGroup(
                line.GetRange(g.Key.Lowest, g.Key.Highest - g.Key.Lowest + 1).AsEnumerable().Reverse().ToList(), g.Order(StringComparer.Ordinal).ToList()))
            .ToList();
    }

    private (int Lowest, int Highest) Declares(List<string> line, string member)
    {
        var highest = 0;
        while (highest + 1 < line.Count && Below(line[highest + 1]).All(t => t == line[0] || _members[t].Contains(member)))
            highest++;

        // A base with nothing below it but what the class under it has cannot be told from that class.
        var lowest = highest;
        while (lowest > 0 && Below(line[lowest - 1]).Append(line[0]).Distinct().Count() == Below(line[highest]).Append(line[0]).Distinct().Count())
            lowest--;
        return (lowest, highest);
    }

    private List<string> Below(string type) => _below.GetValueOrDefault(type) ?? [];

    /// <summary>A type and its bases. Empty when the capture does not record the type. Ends also when a type derives from itself.</summary>
    public List<string> Line(string type)
    {
        var line = new List<string>();
        for (var at = type; at is not null && _types.TryGetValue(at, out var found) && !line.Contains(at); at = found?.Base)
            line.Add(at);
        return line;
    }

    /// <summary>Note the members of an object, and of the objects in it, from the values of the index.</summary>
    public static void Collect(Dictionary<string, HashSet<string>> into, string type, IEnumerable<IndexedValue> values)
    {
        var typeAt = new Dictionary<string, string>(StringComparer.Ordinal) { [""] = type };
        foreach (var value in values)
        {
            if (value is { Kind: ValueKinds.Object, Type: { } own })
                typeAt[value.Path] = own;
            if (LastMember().Match(value.Path) is { Success: true } last && typeAt.TryGetValue(value.Path[..last.Index], out var holder))
                Add(into, holder, last.Groups[1].Value);
        }
    }

    /// <summary>The same from the values of the capture.</summary>
    public static void Collect(Dictionary<string, HashSet<string>> into, string? type, IReadOnlyDictionary<string, ValueNode>? members)
    {
        foreach (var (name, value) in members ?? new Dictionary<string, ValueNode>())
        {
            if (type is not null)
                Add(into, type, name);
            Collect(into, value);
        }
    }

    private static void Collect(Dictionary<string, HashSet<string>> into, ValueNode? value)
    {
        if (value is null)
            return;
        Collect(into, value.TypeName, value.Members);
        foreach (var item in value.Items ?? [])
            Collect(into, item);
        foreach (var entry in value.Entries?.Values ?? Enumerable.Empty<ValueNode>())
            Collect(into, entry);
    }

    private static void Add(Dictionary<string, HashSet<string>> into, string type, string member)
    {
        if (!into.TryGetValue(type, out var members))
            into.Add(type, members = new HashSet<string>(StringComparer.Ordinal));
        members.Add(member);
    }

    /// <summary>The end of a path that is a member of an object, not an item of a list or an entry of a map.</summary>
    [GeneratedRegex(@"(?:^|\.)([A-Za-z_][A-Za-z0-9_]*)$")]
    private static partial Regex LastMember();
}
