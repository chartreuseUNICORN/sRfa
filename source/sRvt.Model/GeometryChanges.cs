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

    ShapeChangedAndMoved,

    /// <summary>
    /// Same shape and placement, but a summary left out the materials of the faces
    /// (<see cref="PlacedShape.FaceMaterials"/> is empty), so whether those changed is not known.
    /// </summary>
    MaterialsNotCompared
}

/// <summary>Compares the geometry of one element across two captures (docs/GEOMETRY-PLAN.md, "Hashes").</summary>
public static class GeometryChanges
{
    /// <summary>
    /// How far two numbers of a shape or a placement may differ and still be one. Coarser than the
    /// hash's 1e-9, so that a number on either side of a rounding boundary is the same number.
    /// </summary>
    public const double Tolerance = 1e-7;

    /// <summary>
    /// Compares hashes, and nothing else. A node that has geometry in only one capture was not changed
    /// but gained or lost it, so the caller decides that case first. Materials are not compared: where both
    /// nodes list them the caller can, and where one could not the result is never
    /// <see cref="GeometryChange.Unchanged"/> but <see cref="GeometryChange.MaterialsNotCompared"/>.
    /// </summary>
    public static GeometryChange Classify(NodeGeometry before, NodeGeometry after) =>
        Classify(before, after, (_, _) => false, (_, _) => false);

    /// <summary>
    /// As <see cref="Classify(NodeGeometry, NodeGeometry)"/>, but where a hash differs the two shapes are
    /// compared by <see cref="SameShape"/>, and the two placements by their numbers within
    /// <see cref="Tolerance"/>, before it counts as a change. Where either shape is only a summary the
    /// hash decides alone, so noise at a rounding boundary can then count as a change.
    /// </summary>
    /// <param name="beforeShapes">The <see cref="DocumentCapture.Geometry"/> or <see cref="FamilyReference.Geometry"/> table <paramref name="before"/> names.</param>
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
            && SameShape(blobBefore, blobAfter), SamePlace);
    }

    /// <summary>
    /// Whether two shapes have the same topology and every number within <see cref="Tolerance"/>,
    /// whatever order either is in. Summaries, build orders and fallback meshes are not compared, so a
    /// shape of which there is only a summary is never the same as another: only its hash can say so.
    /// </summary>
    /// <exception cref="ArgumentException">A shape is malformed; see <see cref="BRepCanonicalizer"/>.</exception>
    public static bool SameShape(GeometryBlob a, GeometryBlob b)
    {
        if (a is null) throw new ArgumentNullException(nameof(a));
        if (b is null) throw new ArgumentNullException(nameof(b));
        if (a.IsSummaryOnly() || b.IsSummaryOnly()) return false;

        // Numbers of either shape that lie close together get one name. With those names in place of
        // the numbers, two shapes that are the same have the same canonical text.
        var names = Names(Numbers(a).Concat(Numbers(b)));
        var format = new GeometryText(v => names.TryGetValue(v, out var name) ? name : GeometryText.Number(v));
        if (!string.Equals(BRepCanonicalizer.Text(a, format), BRepCanonicalizer.Text(b, format), StringComparison.Ordinal))
            return false;

        // A name can stretch over a chain of close numbers, so the pairs are checked as well.
        return Numbers(BRepCanonicalizer.Canonicalize(Unshared(a), format))
            .Zip(Numbers(BRepCanonicalizer.Canonicalize(Unshared(b), format)), Close)
            .All(same => same);
    }

    /// <summary>
    /// With a vertex of its own for every corner of every triangle. Whether triangles share their
    /// vertices is not part of a shape, so it must not decide which numbers are compared.
    /// </summary>
    private static GeometryBlob Unshared(GeometryBlob blob)
    {
        return new GeometryBlob
        {
            Solids = blob.Solids.Select(s => new BRepDef
            {
                Kind = s.Kind,
                Edges = s.Edges,
                Faces = s.Faces.Select(f => f.Mesh is null ? f : new FaceDef
                {
                    Surface = f.Surface, OrientationMatchesSurface = f.OrientationMatchesSurface, Loops = f.Loops, Mesh = Split(f.Mesh)
                }).ToList()
            }).ToList(),
            Meshes = blob.Meshes.Select(Split).ToList(),
            Primitives = blob.Primitives
        };

        static MeshDef Split(MeshDef mesh) => new MeshDef
        {
            Vertices = mesh.Triangles.Select(i => mesh.Vertices[i]).ToList(),
            Triangles = Enumerable.Range(0, mesh.Triangles.Count).ToList()
        };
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

    /// <summary>
    /// Asks three questions about the lists as a whole, each a matter of whether a complete pairing
    /// exists. So the answer does not depend on the order of either list, nor on which shape is paired first.
    /// </summary>
    private static GeometryChange Classify(
        NodeGeometry before, NodeGeometry after, Func<string?, string?, bool> sameShape, Func<TransformDef?, TransformDef?, bool> samePlace)
    {
        if (before is null) throw new ArgumentNullException(nameof(before));
        if (after is null) throw new ArgumentNullException(nameof(after));

        // Elements repeat shapes, and comparing two of them is the expensive part.
        var compared = new Dictionary<(string?, string?), bool>();
        var equalCount = before.Shapes.Count == after.Shapes.Count;

        if (equalCount && Pairs((a, b) => HashedShape(a, b) && HashedPlace(a, b), (a, b) => Place(a, b) && Shape(a, b)))
            return LeavesOutMaterials(before) || LeavesOutMaterials(after) ? GeometryChange.MaterialsNotCompared : GeometryChange.Unchanged;
        if (equalCount && Pairs(HashedShape, Shape))
            return GeometryChange.Moved;

        // With another number of shapes, the places of the shorter list must all be among the other's.
        return Pairs(HashedPlace, Place) ? GeometryChange.ShapeChanged : GeometryChange.ShapeChangedAndMoved;

        bool Pairs(Func<PlacedShape, PlacedShape, bool> surely, Func<PlacedShape, PlacedShape, bool> match) =>
            before.Shapes.Count <= after.Shapes.Count
                ? EachHasPartner(before.Shapes, after.Shapes, surely, match)
                : EachHasPartner(after.Shapes, before.Shapes, (a, b) => surely(b, a), (a, b) => match(b, a));

        bool Place(PlacedShape a, PlacedShape b) => HashedPlace(a, b) || samePlace(a.Placement, b.Placement);

        bool Shape(PlacedShape a, PlacedShape b)
        {
            if (HashedShape(a, b)) return true;
            if (!compared.TryGetValue((a.Shape, b.Shape), out var same))
                compared.Add((a.Shape, b.Shape), same = sameShape(a.Shape, b.Shape));
            return same;
        }
    }

    /// <summary>
    /// Whether every one of <paramref name="few"/> can have a partner of its own in <paramref name="many"/>:
    /// a bipartite matching by augmenting paths.
    /// </summary>
    /// <param name="few">The shorter list.</param>
    /// <param name="many">The longer one.</param>
    /// <param name="surely">A cheap test that implies <paramref name="match"/>. Those pairs are the start.</param>
    /// <param name="match">Whether two may be partners.</param>
    private static bool EachHasPartner(
        List<PlacedShape> few, List<PlacedShape> many, Func<PlacedShape, PlacedShape, bool> surely, Func<PlacedShape, PlacedShape, bool> match)
    {
        var partner = Enumerable.Repeat(-1, many.Count).ToArray();
        var single = new List<int>();
        for (var i = 0; i < few.Count; i++)
        {
            var free = Array.FindIndex(partner, 0, p => p < 0);
            while (free >= 0 && !surely(few[i], many[free]))
                free = Array.FindIndex(partner, free + 1, p => p < 0);
            if (free < 0) single.Add(i);
            else partner[free] = i;
        }

        return single.TrueForAll(i => Find(i, new bool[many.Count]));

        bool Find(int i, bool[] tried)
        {
            for (var j = 0; j < partner.Length; j++)
            {
                if (tried[j] || !match(few[i], many[j])) continue;
                tried[j] = true;
                if (partner[j] >= 0 && !Find(partner[j], tried)) continue;
                partner[j] = i;
                return true;
            }

            return false;
        }
    }

    /// <summary>Whether a summary left out the materials of any shape's faces, so that they cannot be compared.</summary>
    public static bool LeavesOutMaterials(NodeGeometry geometry) => geometry.Shapes.Exists(s => s.FaceMaterials is { Count: 0 });

    private static bool HashedShape(PlacedShape a, PlacedShape b) => string.Equals(a.Shape, b.Shape, StringComparison.Ordinal);

    private static bool HashedPlace(PlacedShape a, PlacedShape b) => string.Equals(a.PlacementHash, b.PlacementHash, StringComparison.Ordinal);

    private static bool SamePlace(TransformDef? a, TransformDef? b)
    {
        if (a is null || b is null) return false;
        return ClosePoints(a.Origin, b.Origin) && ClosePoints(a.BasisX, b.BasisX) && ClosePoints(a.BasisY, b.BasisY) && ClosePoints(a.BasisZ, b.BasisZ)
            && (a.Scale is { } x && b.Scale is { } y ? Close(x, y) : a.Scale is null && b.Scale is null);

        static bool ClosePoints(PointDef? p, PointDef? q) =>
            p is null || q is null ? p is null && q is null : Close(p.X, q.X) && Close(p.Y, q.Y) && Close(p.Z, q.Z);
    }

    private static bool Close(double x, double y) => x.Equals(y) || Math.Abs(x - y) <= Tolerance;
}
