using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Serialization;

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

    /// <summary>
    /// Which members and parameters differ, by class: one line each, with how many nodes and one of their
    /// keys, the most frequent first. Exact, unlike <see cref="Nodes"/>, so that it explains different bytes.
    /// </summary>
    public static List<string> Places(DocumentCapture before, DocumentCapture after)
    {
        var places = new Dictionary<string, (int Count, string Key)>(StringComparer.Ordinal);
        foreach (var key in before.Nodes.Keys.Union(after.Nodes.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            before.Nodes.TryGetValue(key, out var a);
            after.Nodes.TryGetValue(key, out var b);
            foreach (var place in Places(a, b))
            {
                var name = (a ?? b)!.Class + place;
                places[name] = places.TryGetValue(name, out var found) ? (found.Count + 1, found.Key) : (1, key);
            }
        }

        return places.OrderByDescending(p => p.Value.Count).ThenBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $"{p.Value.Count} x {p.Key}, such as {p.Value.Key}").ToList();
    }

    private static IEnumerable<string> Places(Node? a, Node? b)
    {
        if (a is null || b is null)
            return new[] { " (only in one)" };

        var places = Keys(a.Members, b.Members, SameText).Select(m => "." + m)
            .Concat(ParameterPlaces(Parameters(a), Parameters(b))).ToList();
        if (!SameText(a.Geometry, b.Geometry))
            places.Add(" (geometry)");
        if (a.Class != b.Class || a.Category != b.Category || a.Name != b.Name || a.Stub != b.Stub)
            places.Add(" (class, category, name or stub)");
        return places;
    }

    /// <summary>Says so when the values are the same and only the spec is not: older captures did not record it.</summary>
    private static IEnumerable<string> ParameterPlaces(Dictionary<string, List<ParameterEntry>> a, Dictionary<string, List<ParameterEntry>> b)
    {
        var values = new HashSet<string>(
            Keys(a, b, (x, y) => SameText(x.Select(WithoutSpec).ToList(), y.Select(WithoutSpec).ToList())), StringComparer.Ordinal);
        return Keys(a, b, SameText).Select(p => " parameter " + p + (values.Contains(p) ? "" : " (only its spec)"));
    }

    private static ParameterEntry WithoutSpec(ParameterEntry parameter) => new()
    {
        Kind = parameter.Kind,
        Key = parameter.Key,
        StorageType = parameter.StorageType,
        Value = parameter.Value,
        Display = parameter.Display
    };

    /// <summary>Two parameters of one element can have one key.</summary>
    private static Dictionary<string, List<ParameterEntry>> Parameters(Node node) =>
        node.Parameters.GroupBy(p => p.Kind + " " + p.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

    private static bool SameText<T>(T? a, T? b) where T : class =>
        a is null || b is null ? a is null && b is null : string.Equals(CanonicalJson.Serialize(a), CanonicalJson.Serialize(b), StringComparison.Ordinal);

    /// <summary>
    /// What is wrong with a capture of <paramref name="selected"/> alone, given one of everything under the
    /// same manifest. Empty when each of them, and whatever else the part reads in full, is the same in both.
    /// </summary>
    public static List<string> Part(DocumentCapture whole, DocumentCapture part, IReadOnlyCollection<string> selected)
    {
        var problems = new List<string>();
        foreach (var key in selected)
        {
            if (!part.Nodes.TryGetValue(key, out var node) || node.Stub == true)
                problems.Add($"'{key}' was selected and is not read.");
        }

        foreach (var pair in part.Nodes.OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            if (pair.Value.Stub == true)
                continue;
            if (!selected.Contains(pair.Key) && !NotElements.Contains(pair.Value.Class ?? ""))
                problems.Add($"'{pair.Key}' is read and was not selected.");
            else if (!whole.Nodes.TryGetValue(pair.Key, out var other) || !Same(pair.Value, other))
                problems.Add($"'{pair.Key}' is not the same in the capture of everything.");
        }

        return problems;
    }

    /// <summary>The nodes of a capture that <see cref="Part"/> looks at, so that the rest need not be kept, or read back from a spool on disk.</summary>
    public static DocumentCapture WhatPartNeeds(NodeSpool whole, IReadOnlyCollection<string> selected)
    {
        var kept = new HashSet<string>(selected, StringComparer.Ordinal);
        return new DocumentCapture
        {
            Nodes = whole.Outlines().Where(n => kept.Contains(n.Key) || NotElements.Contains(n.Value.Class ?? ""))
                .ToDictionary(n => n.Key, n => whole.Node(n.Key)!, StringComparer.Ordinal)
        };
    }

    /// <summary>At most <paramref name="count"/> of the keys, spread evenly over their ordinal order.</summary>
    public static List<string> Spread(IEnumerable<string> keys, int count)
    {
        var sorted = keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        return sorted.Count <= count
            ? sorted
            : Enumerable.Range(0, count).Select(i => sorted[(int)((long)i * sorted.Count / count)]).ToList();
    }

    /// <summary>Nodes that a selection of elements does not touch.</summary>
    public static readonly HashSet<string> NotElements = new(StringComparer.Ordinal)
    {
        "Autodesk.Revit.DB.Category", "Autodesk.Revit.DB.Document", "Autodesk.Revit.DB.Units", "Autodesk.Revit.DB.Workset"
    };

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
        if (GeometryChanges.LeavesOutMaterials(before.Geometry))
            return "its materials are not in the summary, so they could not be compared";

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
        ElementId = node.ElementId,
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
