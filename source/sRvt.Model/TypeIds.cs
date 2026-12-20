// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace sRvt;

/// <summary>Compares the ids of units, specs and parameter groups (<c>ForgeTypeId.TypeId</c>) without their version.</summary>
/// <remarks>
/// An id ends in the version of its definition (<c>autodesk.unit.unit:feet-1.0.1</c>). That can differ
/// between Revit releases, and even within one session: <c>GetAllMeasurableSpecs</c> has
/// <c>power-2.0.1</c> where <c>SpecTypeId.ElectricalPower</c> has <c>power-2.0.0</c>. It is not part of
/// which unit or spec it is. A capture still stores the id as Revit gave it.
/// </remarks>
public static class TypeIds
{
    private static readonly Regex Version = new(@"(-[0-9]+\.[0-9]+\.[0-9]+)+\z", RegexOptions.CultureInvariant);

    // The same as the pattern of "spec" in docs/schema. Any namespace and version, so that the ids of later releases pass.
    private static readonly Regex Form = new(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+:[A-Za-z0-9_]+(\.[A-Za-z0-9_]+)*(-[0-9][0-9A-Za-z.-]*)?\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// Whether a text has the form of an id: a namespace with a dot in it, a colon, a name, and perhaps a hyphen and a
    /// version. A path, a URL or a sentence does not. It does not say that Revit knows the id.
    /// </summary>
    public static bool IsWellFormed(string? typeId) => typeId is not null && Form.IsMatch(typeId);

    /// <summary>The id without a trailing <c>-major.minor.patch</c>.</summary>
    public static string WithoutVersion(string typeId) => Version.Replace(typeId, "");

    /// <summary>True when both name the same thing, in whatever version.</summary>
    public static bool Same(string? a, string? b) =>
        string.Equals(a, b, StringComparison.Ordinal)
        || (a is not null && b is not null && string.Equals(WithoutVersion(a), WithoutVersion(b), StringComparison.Ordinal));

    /// <summary>
    /// Finds for each key of one map its key in another, when the keys may be ids. Equal keys are paired
    /// first. What is left is paired without the version, but only one to one: where a document has two
    /// versions of one id, they stay two.
    /// </summary>
    /// <returns>For each paired key of <paramref name="keys"/>, its key among <paramref name="others"/>.</returns>
    public static Dictionary<string, string> Pair(ICollection<string> keys, ICollection<string> others)
    {
        var known = new HashSet<string>(others, StringComparer.Ordinal);
        var pairs = keys.Where(known.Contains).ToDictionary(k => k, k => k, StringComparer.Ordinal);
        if (pairs.Count == keys.Count || pairs.Count == others.Count) return pairs;

        var free = others.Where(k => !pairs.ContainsKey(k) && IsId(k)).ToLookup(WithoutVersion, StringComparer.Ordinal);
        foreach (var group in keys.Where(k => !pairs.ContainsKey(k) && IsId(k)).GroupBy(WithoutVersion, StringComparer.Ordinal).ToList())
        {
            if (group.Count() == 1 && free[group.Key].Count() == 1)
                pairs[group.Single()] = free[group.Key].Single();
        }

        return pairs;
    }

    /// <summary>A key can be any text, such as a name that ends like a version. An id has a namespace.</summary>
    private static bool IsId(string key) => key.IndexOf(':') > 0;
}
