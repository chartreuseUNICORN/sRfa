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
    /// <summary>Nodes that are not elements, so no count of elements can include them.</summary>
    private static readonly HashSet<string> NotElements = new(StringComparer.Ordinal)
    {
        "Autodesk.Revit.DB.Category", "Autodesk.Revit.DB.Units"
    };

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
    public CaptureCoverage Finish(IReadOnlyDictionary<string, Node> nodes, Func<string, bool> isGeometryOnly,
        IEnumerable<NotCapturedArea> notCaptured, ICollection<string> warnings)
    {
        var missed = 0;
        foreach (var pair in nodes)
        {
            if (pair.Value.Class is not { Length: > 0 } nodeClass || NotElements.Contains(nodeClass)) continue;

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

        return new CaptureCoverage { Classes = _classes, NotCaptured = notCaptured.ToList() };
    }

    private ClassCoverage Class(string name)
    {
        if (!_classes.TryGetValue(name, out var counts))
            _classes[name] = counts = new ClassCoverage();
        return counts;
    }

    private static string Text(int count) => count.ToString(CultureInfo.InvariantCulture);
}
