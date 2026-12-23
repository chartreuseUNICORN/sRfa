using System.Text.Json.Serialization;

namespace sRvt.Explorer;

/// <param name="Name">Full name of the class; the empty text for the objects that have none.</param>
/// <param name="Base">Another entry. Null for a class without a base, or whose base the capture does not record.</param>
/// <param name="Count">Objects of exactly this class, stubs included. Those of derived classes are not counted.</param>
/// <param name="Stubs">How many of them are stubs.</param>
internal sealed record ClassEntry(
    string Name, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Base, int Count, int Stubs);

/// <summary>The classes that have objects, and what they derive from.</summary>
internal static class ClassHierarchy
{
    /// <param name="classes">The classes with objects.</param>
    /// <param name="types">What the capture says of its types. Null when it says nothing, which gives a list without bases.</param>
    /// <returns>By name, each class once. Following <see cref="ClassEntry.Base"/> always ends, whatever the capture says.</returns>
    public static IReadOnlyList<ClassEntry> Of(IReadOnlyList<Group> classes, IReadOnlyDictionary<string, TypeDef>? types)
    {
        var bases = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var group in classes)
        {
            var line = new HashSet<string>(StringComparer.Ordinal);
            for (var name = group.Name; name is not null && !bases.ContainsKey(name);)
            {
                line.Add(name);
                var above = name != "" && types?.GetValueOrDefault(name)?.Base is { Length: > 0 } recorded ? recorded : null;
                // A file can say that a class derives from itself, through others or not.
                if (above is not null && line.Contains(above))
                    above = null;
                bases.Add(name, above);
                name = above;
            }
        }

        var counts = classes.ToDictionary(g => g.Name ?? "", StringComparer.Ordinal);
        return bases.OrderBy(b => b.Key == "").ThenBy(b => b.Key, StringComparer.Ordinal)
            .Select(b => counts.GetValueOrDefault(b.Key) is { } group
                ? new ClassEntry(b.Key, b.Value, group.Count, group.Stubs)
                : new ClassEntry(b.Key, b.Value, 0, 0)).ToList();
    }
}
