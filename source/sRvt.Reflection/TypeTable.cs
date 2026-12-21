// sRvt: not part of upstream LookupEngine.
using System.Globalization;
using sRvt.Reflection.Walker;

namespace sRvt.Reflection;

/// <summary>
/// Builds <see cref="DocumentCapture.Types"/> for a finished capture. The numbers are those of the
/// product that is running, so this belongs to the capture itself and cannot be done later from the file.
/// </summary>
public static class TypeTable
{
    /// <summary>
    /// What <see cref="TypeUses"/> finds in <paramref name="capture"/>, looked up with
    /// <paramref name="resolve"/>. A name that cannot be looked up is left out, and
    /// <paramref name="warnings"/> gets one entry with the number of those.
    /// </summary>
    public static Dictionary<string, TypeDef> Build(DocumentCapture capture, Func<string, Type?> resolve, ICollection<string> warnings) =>
        Build(TypeUses.Of(capture), resolve, warnings);

    /// <summary>As the other overload, for <paramref name="uses"/> gathered a node at a time.</summary>
    public static Dictionary<string, TypeDef> Build(TypeUses uses, Func<string, Type?> resolve, ICollection<string> warnings)
    {
        if (uses is null) throw new ArgumentNullException(nameof(uses));
        var table = new Dictionary<string, TypeDef>(StringComparer.Ordinal);
        var unknown = 0;

        foreach (var name in uses.Types)
        {
            if (Resolve(name, resolve) is not { } type || !AddWithBases(table, name, type))
                unknown++;
        }

        foreach (var pair in uses.EnumNames)
        {
            if (Resolve(pair.Key, resolve) is not { IsEnum: true } type)
            {
                unknown++;
                continue;
            }

            var values = new Dictionary<string, long>(StringComparer.Ordinal);
            var missing = pair.Value.Where(name => !TryAdd(values, type, name)).ToList();
            unknown += missing.Count;

            // A value whose name is missing from a type that is there would not validate.
            if (!uses.EnumValues.TryGetValue(pair.Key, out var byValue) || !missing.Exists(byValue.Contains))
                table[pair.Key] = new TypeDef { Values = values };
        }

        // Only the number: a name that is not a type or a member can be any text.
        if (unknown > 0)
            warnings.Add($"types: {unknown.ToString(CultureInfo.InvariantCulture)} names could not be looked up and are not in the type table.");
        return table;
    }

    private static Type? Resolve(string name, Func<string, Type?> resolve)
    {
        try
        {
            return resolve(name);
        }
        catch (Exception)
        {
            // Type lookup throws for some malformed names even when asked not to.
            return null;
        }
    }

    private static bool AddWithBases(Dictionary<string, TypeDef> table, string name, Type type)
    {
        var found = new List<(string Name, TypeDef Type)>();
        try
        {
            for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
            {
                var parent = current.IsEnum || current.BaseType == typeof(object) ? null : current.BaseType;
                found.Add((current == type ? name : TypeNames.Format(current), new TypeDef { Base = parent is null ? null : TypeNames.Format(parent) }));
                if (parent is null) break;
            }
        }
        catch (Exception)
        {
            // A base in an assembly that cannot be loaded.
            return false;
        }

        foreach (var (key, definition) in found)
            table[key] = definition;
        return true;
    }

    /// <summary>Also reads what an undefined value or a combination of flags is written as: "5", "A, B".</summary>
    private static bool TryAdd(Dictionary<string, long> values, Type type, string name)
    {
        try
        {
            values[name] = Convert.ToInt64(Enum.Parse(type, name), CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException)
        {
            return false;
        }
    }
}
