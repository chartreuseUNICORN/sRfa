using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace sRvt;

/// <summary>What happened to a node's geometry between two captures.</summary>
public enum GeometryChange
{
    Unchanged,

    /// <summary>Same shape, different placement.</summary>
    Moved,

    /// <summary>Different shape, same placement.</summary>
    ShapeChanged,

    ShapeChangedAndMoved
}

/// <summary>Compares the geometry of one element across two captures (docs/GEOMETRY-PLAN.md, "Hashes").</summary>
public static class GeometryChanges
{
    /// <summary>
    /// How far two numbers may differ and still be one, in <see cref="SameShape"/>. Coarser than the
    /// hash's 1e-9, so that a number on either side of a rounding boundary is the same number.
    /// </summary>
    public const double Tolerance = 1e-7;

    /// <summary>
    /// Compares hashes, and nothing else. A node that has geometry in only one capture was not changed
    /// but gained or lost it, so the caller decides that case first.
    /// </summary>
    public static GeometryChange Classify(NodeGeometry before, NodeGeometry after) =>
        Classify(before, after, (_, _) => false);

    /// <summary>
    /// As <see cref="Classify(NodeGeometry, NodeGeometry)"/>, but where a hash differs the two shapes are
    /// compared by <see cref="SameShape"/> before it counts as a change.
    /// </summary>
    /// <param name="beforeShapes">The <see cref="DocumentCapture.Geometry"/> table <paramref name="before"/> names.</param>
    /// <param name="afterShapes">The same for <paramref name="after"/>.</param>
    public static GeometryChange Classify(
        NodeGeometry before,
        NodeGeometry after,
        IReadOnlyDictionary<string, GeometryBlob> beforeShapes,
        IReadOnlyDictionary<string, GeometryBlob> afterShapes)
    {
        if (beforeShapes is null) throw new ArgumentNullException(nameof(beforeShapes));
        if (afterShapes is null) throw new ArgumentNullException(nameof(afterShapes));

        return Classify(before, after, (a, b) =>
            a is not null && b is not null
            && beforeShapes.TryGetValue(a, out var blobBefore) && afterShapes.TryGetValue(b, out var blobAfter)
            && SameShape(blobBefore, blobAfter));
    }

    /// <summary>
    /// Whether two shapes have the same topology and every number within <see cref="Tolerance"/>,
    /// whatever order either is in. Summaries, build orders and fallback meshes are not compared.
    /// </summary>
    /// <exception cref="ArgumentException">A shape is malformed; see <see cref="BRepCanonicalizer"/>.</exception>
    public static bool SameShape(GeometryBlob a, GeometryBlob b)
    {
        if (a is null) throw new ArgumentNullException(nameof(a));
        if (b is null) throw new ArgumentNullException(nameof(b));

        // Numbers of either shape that lie close together get one name. With those names in place of
        // the numbers, two shapes that are the same have the same canonical text.
        var names = Names(Numbers(a).Concat(Numbers(b)));
        var format = new GeometryText(v => names.TryGetValue(v, out var name) ? name : GeometryText.Number(v));
        if (!string.Equals(BRepCanonicalizer.Text(a, format), BRepCanonicalizer.Text(b, format), StringComparison.Ordinal))
            return false;

        // A name can stretch over a chain of close numbers, so the pairs are checked as well.
        return Numbers(BRepCanonicalizer.Canonicalize(a, format))
            .Zip(Numbers(BRepCanonicalizer.Canonicalize(b, format)), (x, y) => x.Equals(y) || Math.Abs(x - y) <= Tolerance)
            .All(same => same);
    }

    private static List<double> Numbers(GeometryBlob blob)
    {
        var numbers = new List<double>();
        BRepCanonicalizer.Visit(blob, new GeometryText(v =>
        {
            numbers.Add(v);
            return "";
        }));
        return numbers;
    }

    private static Dictionary<double, string> Names(IEnumerable<double> numbers)
    {
        var names = new Dictionary<double, string>();
        var previous = double.NegativeInfinity;
        var group = 0;
        foreach (var number in numbers.Where(n => !double.IsNaN(n) && !double.IsInfinity(n)).Distinct().OrderBy(n => n))
        {
            if (number - previous > Tolerance) group++;
            names.Add(number, "#" + group.ToString(CultureInfo.InvariantCulture));
            previous = number;
        }

        return names;
    }

    private static GeometryChange Classify(NodeGeometry before, NodeGeometry after, Func<string?, string?, bool> sameShape)
    {
        if (before is null) throw new ArgumentNullException(nameof(before));
        if (after is null) throw new ArgumentNullException(nameof(after));

        // Pair each shape with one it equals, first those that did not move either.
        var pending = after.Shapes.ToList();
        var unpaired = before.Shapes
            .Where(shape => !Take(p => SameHash(p.Shape, shape.Shape) && SameHash(p.PlacementHash, shape.PlacementHash)))
            .ToList();

        var moved = false;
        var changed = unpaired.Count != pending.Count;
        foreach (var shape in unpaired)
        {
            if (Take(p => SameHash(p.PlacementHash, shape.PlacementHash) && sameShape(shape.Shape, p.Shape)))
                continue;

            if (Take(p => SameHash(p.Shape, shape.Shape)) || Take(p => sameShape(shape.Shape, p.Shape)))
            {
                moved = true;
                continue;
            }

            changed = true;
            if (pending.Count > 0 && !Take(p => SameHash(p.PlacementHash, shape.PlacementHash)))
                moved = true;
        }

        return (changed, moved) switch
        {
            (false, false) => GeometryChange.Unchanged,
            (false, true) => GeometryChange.Moved,
            (true, false) => GeometryChange.ShapeChanged,
            (true, true) => GeometryChange.ShapeChangedAndMoved
        };

        bool Take(Predicate<PlacedShape> match)
        {
            var index = pending.FindIndex(match);
            if (index < 0) return false;
            pending.RemoveAt(index);
            return true;
        }
    }

    private static bool SameHash(string? a, string? b) => string.Equals(a, b, StringComparison.Ordinal);
}
