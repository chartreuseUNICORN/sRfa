using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace sRvt.Capture.Project;

/// <summary>
/// Keys for values that are held per spec. Revit-free, so that it is tested headlessly.
/// </summary>
/// <remarks>
/// A spec's <c>TypeId</c> ends in a schema version (<c>autodesk.spec.aec.electrical:power-2.0.1</c>),
/// and one Revit session gives the same spec different ones: <c>GetAllMeasurableSpecs</c> has
/// <c>power-2.0.1</c>, <c>SpecTypeId.ElectricalPower</c> has <c>power-2.0.0</c>. The version is not
/// part of which spec it is, so it is not part of the key.
/// </remarks>
internal static class SpecKeys
{
    private static readonly Regex Version = new(@"(-[0-9]+\.[0-9]+\.[0-9]+)+\z", RegexOptions.CultureInvariant);

    /// <summary>The id without a trailing <c>-major.minor.patch</c>.</summary>
    public static string WithoutVersion(string typeId) => Version.Replace(typeId, "");

    /// <summary>
    /// Each spec with its key. Where several differ only in version, the one whose id sorts first has
    /// the key and the others keep their whole id, so that none is lost. One that is listed again under
    /// the same id is the same spec, and is dropped.
    /// </summary>
    /// <param name="specs">In any order; it does not affect which key a spec gets.</param>
    /// <param name="typeId">The spec's whole id.</param>
    /// <param name="problems">Receives one text per key that several specs share, and one per spec listed more than once.</param>
    public static List<KeyValuePair<string, T>> Assign<T>(IEnumerable<T> specs, Func<T, string> typeId, ICollection<string> problems)
    {
        var keyed = new List<KeyValuePair<string, T>>();
        foreach (var group in specs.GroupBy(s => WithoutVersion(typeId(s)), StringComparer.Ordinal))
        {
            var ordered = new List<T>();
            foreach (var same in group.GroupBy(typeId, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                ordered.Add(same.First());
                if (same.Count() is > 1 and var count)
                    problems.Add($"spec '{same.Key}' is listed {count.ToString(CultureInfo.InvariantCulture)} times; it is kept once.");
            }

            keyed.Add(new KeyValuePair<string, T>(group.Key, ordered[0]));
            if (ordered.Count == 1)
                continue;

            keyed.AddRange(ordered.Skip(1).Select(s => new KeyValuePair<string, T>(typeId(s), s)));
            problems.Add($"specs {string.Join(", ", ordered.Select(s => "'" + typeId(s) + "'"))} differ only in version; " +
                         $"the first is keyed '{group.Key}', the others by their whole id.");
        }

        return keyed;
    }
}
