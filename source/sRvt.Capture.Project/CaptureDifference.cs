using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt.Capture.Project;

/// <summary>
/// What differs between two captures, by key: enough for <see cref="GeometryCaptureCheck"/> to say
/// that an edit changed one element and nothing else. Not the graph diff of
/// docs/PROJECT-CAPTURE-PLAN.md, step 8. Revit-free, so that it is tested headlessly.
/// </summary>
internal static class CaptureDifference
{
    /// <summary>Keys of the nodes that differ or that only one capture has, in ordinal order.</summary>
    public static List<string> Nodes(DocumentCapture before, DocumentCapture after) =>
        Keys(before.Nodes, after.Nodes, Same);

    /// <summary>The same for <see cref="DocumentCapture.Geometry"/>.</summary>
    public static List<string> Shapes(DocumentCapture before, DocumentCapture after) =>
        Keys(before.Geometry, after.Geometry, (a, b) => DocumentCaptureComparer.Instance.Equals(
            new DocumentCapture { Geometry = { ["x"] = a } }, new DocumentCapture { Geometry = { ["x"] = b } }));

    /// <summary>The warnings only one capture has, counting repeats, in ordinal order.</summary>
    public static List<string> Warnings(DocumentCapture before, DocumentCapture after) =>
        Only(before.Warnings, after.Warnings).Concat(Only(after.Warnings, before.Warnings)).OrderBy(w => w, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Null when the node's geometry moved and nothing else about the node changed; otherwise what
    /// else is different.
    /// </summary>
    public static string? BesidesPlacement(Node before, Node after)
    {
        if (before.Geometry is null || after.Geometry is null)
            return "it has geometry in only one of them, or in neither";
        if (!Same(WithoutGeometry(before), WithoutGeometry(after)))
            return "its members, parameters, name, class or category changed";
        if (!Contents(before.Geometry).SequenceEqual(Contents(after.Geometry), StringComparer.Ordinal))
            return "its shapes or their materials changed";

        var change = GeometryChanges.Classify(before.Geometry, after.Geometry);
        return change == GeometryChange.Moved ? null : "its geometry is " + change;
    }

    /// <summary>By content: changing how units are shown is not an edit of the element.</summary>
    public static bool Same(Node a, Node b) => DocumentCaptureComparer.Content.Equals(
        new DocumentCapture { Nodes = { ["x"] = a } }, new DocumentCapture { Nodes = { ["x"] = b } });

    public static Node WithoutGeometry(Node node) => new()
    {
        Class = node.Class,
        Category = node.Category,
        Name = node.Name,
        Stub = node.Stub,
        Members = node.Members,
        Parameters = node.Parameters
    };

    /// <summary>Each shape with its materials, without where it is.</summary>
    private static IEnumerable<string> Contents(NodeGeometry geometry) => geometry.Shapes
        .Select(s => s.Shape + "\n" + (s.FaceMaterials is null ? "" : string.Join("\n", s.FaceMaterials)))
        .OrderBy(s => s, StringComparer.Ordinal);

    private static IEnumerable<string> Only(List<string> these, List<string> others)
    {
        var left = others.GroupBy(w => w, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return these.Where(w => !left.TryGetValue(w, out var count) || (left[w] = count - 1) < 0).ToList();
    }

    private static List<string> Keys<T>(Dictionary<string, T> before, Dictionary<string, T> after, Func<T, T, bool> same) =>
        before.Keys.Union(after.Keys)
            .Where(k => !before.TryGetValue(k, out var a) || !after.TryGetValue(k, out var b) || !same(a, b))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
}
