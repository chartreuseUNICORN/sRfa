// Revit-free: compiled into tests/sRvt.Reflection.Tests as well.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Geometry;

/// <summary>
/// Describes how two reads of one element differ, so that the causes can be told apart: noise in the
/// last digits (same keys, tiny differences), another choice made on rebuilding (build order or
/// fallback), or wrong data (other keys, large differences).
/// </summary>
internal static class ReadDifference
{
    private const int Shown = 8;

    /// <summary>One read: the node, its blobs by key and the problems reported.</summary>
    internal sealed class Read
    {
        public Read(NodeGeometry? node, IReadOnlyDictionary<string, GeometryBlob> blobs, IReadOnlyList<string> problems)
        {
            Node = node;
            Blobs = blobs;
            Problems = problems;
        }

        public NodeGeometry? Node { get; }

        public IReadOnlyDictionary<string, GeometryBlob> Blobs { get; }

        public IReadOnlyList<string> Problems { get; }

        /// <summary>The blobs of the node's shapes, in the node's order.</summary>
        internal IEnumerable<GeometryBlob> Shapes => (Node?.Shapes ?? new List<PlacedShape>()).Select(s => Blobs[s.Shape!]);
    }

    /// <summary>What differs, on one line.</summary>
    public static string Describe(Read first, Read second)
    {
        if (first.Node is null || second.Node is null)
            return $"geometry in the first read: {YesNo(first.Node is not null)}, in the second: {YesNo(second.Node is not null)}; {Problems(first, second)}";

        return string.Join("; ",
            "shape keys " + Same(first.Node.Shapes.Select(s => s.Shape), second.Node.Shapes.Select(s => s.Shape)),
            "placement hashes " + Same(first.Node.Shapes.Select(s => s.PlacementHash), second.Node.Shapes.Select(s => s.PlacementHash)),
            "compared by number: " + GeometryChanges.Classify(first.Node, second.Node, first.Blobs, second.Blobs),
            "build orders " + Same(Orders(first), Orders(second)),
            "fallback meshes " + Same(Fallbacks(first), Fallbacks(second)),
            Problems(first, second),
            Lines(Text(first), Text(second)));
    }

    /// <summary>The problems of both reads when they differ.</summary>
    public static string Problems(Read first, Read second) => first.Problems.SequenceEqual(second.Problems)
        ? "problems same"
        : $"problems DIFFER, first [{string.Join(" | ", first.Problems)}], second [{string.Join(" | ", second.Problems)}]";

    /// <summary>
    /// The lines only one of two texts has. They are compared in no order, because one number can
    /// change the order of everything. A number is shown beside the nearest one of its name.
    /// </summary>
    public static string Lines(string first, string second)
    {
        var gone = Only(first, second);
        var come = Only(second, first);
        var pairs = new List<(string Name, double From, double To)>();
        foreach (var line in gone.ToList())
        {
            if (Number(line) is not { } from)
                continue;

            var nearest = come.Where(l => Number(l)?.Name == from.Name)
                .OrderBy(l => Math.Abs(Number(l)!.Value.Value - from.Value))
                .FirstOrDefault();
            if (nearest is null)
                continue;

            pairs.Add((from.Name, from.Value, Number(nearest)!.Value.Value));
            gone.Remove(line);
            come.Remove(nearest);
        }

        var text = $"{pairs.Count} numbers differ";
        if (pairs.Count > 0)
        {
            text += string.Format(CultureInfo.InvariantCulture, " by at most {0:E1}: ", pairs.Max(p => Math.Abs(p.To - p.From))) +
                    string.Join(", ", pairs.OrderByDescending(p => Math.Abs(p.To - p.From)).Take(Shown)
                        .Select(p => string.Format(CultureInfo.InvariantCulture, "{0} {1:G17} -> {2:G17}", p.Name, p.From, p.To)));
        }

        return text + Rest("only in the first", gone) + Rest("only in the second", come);

        static string Rest(string title, List<string> lines) =>
            lines.Count == 0 ? "" : $"; {lines.Count} lines {title}: {string.Join(" ", lines.Take(Shown))}";
    }

    private static List<string> Only(string these, string others)
    {
        var left = others.Split('\n').GroupBy(Plain).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return these.Split('\n').Select(Plain).Where(l => !left.TryGetValue(l, out var count) || (left[l] = count - 1) < 0).ToList();
    }

    private static string Plain(string line) => line.Trim().TrimEnd(',');

    /// <summary>A line of JSON that holds a number, with its property name; empty in a list.</summary>
    private static (string Name, double Value)? Number(string line)
    {
        var colon = line.LastIndexOf(": ", StringComparison.Ordinal);
        return double.TryParse(line.Substring(colon < 0 ? 0 : colon + 2), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? (colon < 0 ? "" : line.Substring(0, colon), value)
            : null;
    }

    private static string Text(Read read) =>
        CanonicalJson.Serialize(read.Node!) + "\n" + string.Join("\n", read.Shapes.Select(b => CanonicalJson.Serialize(b)));

    private static IEnumerable<string?> Orders(Read read) =>
        read.Shapes.SelectMany(b => b.Solids).Select(s => s.BuildOrder is null ? null : string.Join(",", s.BuildOrder));

    private static IEnumerable<string?> Fallbacks(Read read) =>
        read.Shapes.SelectMany(b => b.Solids).Select(s => s.Fallback is null ? null : CanonicalJson.Serialize(s.Fallback));

    private static string Same(IEnumerable<string?> a, IEnumerable<string?> b) => a.SequenceEqual(b) ? "same" : "DIFFER";

    private static string YesNo(bool value) => value ? "yes" : "no";
}
