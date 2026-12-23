using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace sRvt.Capture.Project;

/// <summary>
/// Counts the elements of a document by class, and which of them a capture holds. Revit-free, so it is
/// tested without Revit.
/// </summary>
internal sealed class CoverageCount
{
    private const string LeftOutArea = "methods that are not stored state";

    private const string LeftOutReason =
        "Revit computes each from other state, or offers no setter for it; the scope manifest lists the exceptions. Not recorded on at least one object.";

    private const string NotOpenedArea = "objects that are not of the model";

    private const string NotOpenedReason =
        "The member gave an object whose type is not in the Revit API. What is in it is not recorded.";

    private const string SkippedArea = "members that need an argument";

    private const string SkippedReason =
        "The Revit API gives each only for an argument, such as a view, an index or a point, and the capture does not choose one. Not recorded on at least one object.";

    private readonly Dictionary<string, ClassCoverage> _classes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _classByKey = new(StringComparer.Ordinal);
    private int _unreadable;

    /// <summary>Count one element of the document. One that cannot be read is counted as that and does not stop the rest.</summary>
    public void Add(Func<string> key, Func<string?> className)
    {
        string? name;
        try
        {
            name = className();
        }
        catch (Exception)
        {
            name = null;
        }

        if (string.IsNullOrEmpty(name))
        {
            _unreadable++;
            return;
        }

        Class(name!).Present++;
        try
        {
            _classByKey[key()] = name!;
        }
        catch (Exception)
        {
            // Present all the same. The capture could not have made a node for it either.
        }
    }

    /// <summary>The coverage of a capture with these <paramref name="nodes"/>, after every element was added.</summary>
    /// <param name="leftOut">The methods the walker left out, which become one more area.</param>
    /// <param name="nodes">Each node of the capture once. Only their keys, classes and <see cref="Node.Stub"/> are read.</param>
    public CaptureCoverage Finish(IEnumerable<KeyValuePair<string, Node>> nodes, Func<string, bool> isGeometryOnly,
        IEnumerable<NotCapturedArea> notCaptured, IEnumerable<string> leftOut, ICollection<string> warnings)
    {
        var missed = 0;
        foreach (var pair in nodes)
        {
            if (pair.Value.Class is not { Length: > 0 } nodeClass || CaptureDifference.NotElements.Contains(nodeClass)) continue;

            if (!_classByKey.TryGetValue(pair.Key, out var name))
            {
                // It is in the document, or there would be no node.
                name = nodeClass;
                Class(name).Present++;
                missed++;
            }

            var counts = Class(name);
            if (pair.Value.Stub == true) counts.Stub++;
            else if (isGeometryOnly(pair.Key)) counts.GeometryOnly++;
            else counts.Captured++;
        }

        if (_unreadable > 0)
            warnings.Add($"coverage: the class of {Text(_unreadable)} elements could not be read; they are not counted.");
        if (missed > 0)
            warnings.Add($"coverage: {Text(missed)} elements have a node but were not found when the document was counted; they were added.");

        var areas = notCaptured.ToList();
        var members = leftOut.Distinct(StringComparer.Ordinal).OrderBy(m => m, StringComparer.Ordinal).ToList();
        if (members.Count > 0)
            areas.Add(new NotCapturedArea { Area = LeftOutArea, Reason = LeftOutReason, Members = members });

        return new CaptureCoverage { Classes = _classes, NotCaptured = areas };
    }

    private ClassCoverage Class(string name)
    {
        if (!_classes.TryGetValue(name, out var counts))
            _classes[name] = counts = new ClassCoverage();
        return counts;
    }

    /// <summary>
    /// The areas of a manifest that a capture ran into: what it excludes, and the members it denies, by
    /// the names that the walker reported. Last, the members whose objects the walker did not open.
    /// </summary>
    /// <param name="manifest">The manifest of the capture.</param>
    /// <param name="denied">The members by the entry of the manifest that denies them.</param>
    /// <param name="notOpened">The members that gave an object that is not of the model.</param>
    public static List<NotCapturedArea> Areas(ScopeManifest manifest, IReadOnlyDictionary<string, SortedSet<string>> denied,
        IReadOnlyCollection<string> notOpened)
    {
        var areas = new List<NotCapturedArea>(manifest.NotCaptured);
        if (manifest.Roots.Any(r => r.Source == ScopeSources.Elements))
            areas.AddRange((manifest.Excluded ?? new()).Select(e => new NotCapturedArea { Area = e.Area, Reason = e.Reason }));
        foreach (var group in manifest.DeniedMembers ?? new())
        {
            var members = group.Members!.SelectMany(m => denied.TryGetValue(m, out var found) ? found : Enumerable.Empty<string>())
                .Distinct(StringComparer.Ordinal).OrderBy(m => m, StringComparer.Ordinal).ToList();
            if (members.Count > 0)
                areas.Add(new NotCapturedArea { Area = group.Area, Reason = group.Reason, Members = members });
        }

        if (notOpened.Count > 0)
            areas.Add(new NotCapturedArea
            {
                Area = NotOpenedArea, Reason = NotOpenedReason, Members = notOpened.OrderBy(m => m, StringComparer.Ordinal).ToList()
            });

        return areas;
    }

    /// <summary>
    /// Adds the area of the members that were not read because they need an argument, if any is left: not one
    /// that another area of the same file names, nor one that the capture holds in another form
    /// (<see cref="ScopeManifest.CapturedElsewhere"/>).
    /// </summary>
    /// <param name="areas">The other areas of the capture, except that of <paramref name="leftOut"/>.</param>
    /// <param name="manifest">The manifest of the capture.</param>
    /// <param name="skipped">The members, as the walker reported them.</param>
    /// <param name="leftOut">The methods the walker left out, which <see cref="Finish"/> makes an area of.</param>
    public static void AddSkipped(List<NotCapturedArea> areas, ScopeManifest manifest, IEnumerable<string> skipped, IEnumerable<string> leftOut)
    {
        var named = new HashSet<string>(areas.SelectMany(a => a.Members ?? new List<string>()).Concat(leftOut), StringComparer.Ordinal);
        var elsewhere = (manifest.CapturedElsewhere ?? new())
            .Where(c => !c.OnlyWithGeometry || manifest.Geometry != GeometryLevel.None).ToList();
        var members = skipped.Where(m => !named.Contains(m) && !elsewhere.Exists(c => c.Names(m)))
            .Distinct(StringComparer.Ordinal).OrderBy(m => m, StringComparer.Ordinal).ToList();
        if (members.Count > 0)
            areas.Add(new NotCapturedArea { Area = SkippedArea, Reason = SkippedReason, Members = members });
    }

    private static string Text(int count) => count.ToString(CultureInfo.InvariantCulture);
}
