namespace sRvt.Explorer;

/// <summary>The volume of a space or room, to tell what is in it.</summary>
/// <remarks>
/// A line straight up from a point inside a solid meets its faces an odd number of times. Vertical faces are never met, so
/// for a room with a flat floor and ceiling only those two matter, whatever its walls are. A solid with a sloped face that is
/// not flat, or an edge that is neither a line nor an arc, cannot be tested so, and its box is used.
/// </remarks>
internal sealed class SpaceVolume
{
    private const double Flat = 1e-9;

    /// <summary>One flat face that is not vertical: z = Z + X*x + Y*y above its outline.</summary>
    private sealed record Face(double Z, double X, double Y, List<(double X, double Y)[]> Loops);

    private readonly List<Face>? _faces;

    private SpaceVolume(string key, (double X, double Y, double Z) min, (double X, double Y, double Z) max, List<Face>? faces) =>
        (Key, Min, Max, _faces) = (key, min, max, faces);

    public string Key { get; }

    public (double X, double Y, double Z) Min { get; }

    public (double X, double Y, double Z) Max { get; }

    /// <summary>False when only the box is known, which holds more than the space does unless that is a box itself.</summary>
    public bool Exact => _faces is not null;

    public double Size => (Max.X - Min.X) * (Max.Y - Min.Y) * (Max.Z - Min.Z);

    /// <param name="key">The space.</param>
    /// <param name="min">The corner of its box with the smallest coordinates.</param>
    /// <param name="max">The one with the largest.</param>
    /// <param name="geometry">Its shapes. Null when the capture has only the box.</param>
    /// <param name="shape">Reads a shape by its hash.</param>
    public static SpaceVolume Of(string key, (double, double, double) min, (double, double, double) max, NodeGeometry? geometry, Func<string, GeometryBlob?> shape)
    {
        var faces = new List<Face>();
        var solids = 0;
        foreach (var placed in geometry?.Shapes ?? [])
        {
            foreach (var solid in (placed.Shape is { } hash ? shape(hash) : null)?.Solids ?? [])
            {
                solids++;
                var place = Place(placed.Placement);
                if (place is null || solid.Fallback is not null || !solid.Faces.TrueForAll(face => Add(faces, solid, face, place)))
                    return new SpaceVolume(key, min, max, null);
            }
        }

        return new SpaceVolume(key, min, max, solids > 0 && faces.Count > 1 ? faces : null);
    }

    public bool Holds((double X, double Y, double Z) p)
    {
        if (!(p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y && p.Z >= Min.Z && p.Z <= Max.Z))
            return false;
        if (_faces is null)
            return true;

        var inside = false;
        foreach (var face in _faces)
        {
            if (face.Z + face.X * p.X + face.Y * p.Y > p.Z && Within(face.Loops, p.X, p.Y))
                inside = !inside;
        }

        return inside;
    }

    /// <summary>Whether a point is inside an outline, by the edges to its right. Holes are loops too, so they count themselves out.</summary>
    private static bool Within(List<(double X, double Y)[]> loops, double x, double y)
    {
        var inside = false;
        foreach (var loop in loops)
        {
            for (int i = 0, j = loop.Length - 1; i < loop.Length; j = i++)
            {
                var (a, b) = (loop[i], loop[j]);
                if (a.Y > y != b.Y > y && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }
        }

        return inside;
    }

    /// <summary>False when the face makes the solid one that cannot be tested.</summary>
    private static bool Add(List<Face> faces, BRepDef solid, FaceDef face, Func<Vector, bool, Vector> place)
    {
        if (face.Surface?.Members is not { } surface)
            return false;
        switch (Last(face.Surface.Type))
        {
            case "CylindricalSurface" when At(surface, "Axis") is { } axis:
                axis = place(axis, false);
                return Math.Abs(axis.X) < 1e-6 && Math.Abs(axis.Y) < 1e-6;
            case "Plane" when At(surface, "Normal") is { } normal && At(surface, "Origin") is { } origin:
                (normal, origin) = (place(normal, false), place(origin, true));
                // Of length 1 unless the placement scales; one nearly vertical would put the point far off.
                if (Math.Abs(normal.Z) < Flat)
                    return true;
                var loops = new List<(double, double)[]>();
                foreach (var loop in face.Loops)
                {
                    var points = new List<(double, double)>();
                    foreach (var use in loop.CoEdges)
                    {
                        var curve = use.EdgeId >= 0 && use.EdgeId < solid.Edges.Count && solid.Edges[use.EdgeId].Id == use.EdgeId
                            ? solid.Edges[use.EdgeId].Curve : solid.Edges.Find(e => e.Id == use.EdgeId)?.Curve;
                        if (Points(curve) is not { } along)
                            return false;
                        if (use.Reversed)
                            along.Reverse();
                        // The end of one edge is the start of the next.
                        points.AddRange(along.SkipLast(1).Select(p => place(p, true)).Select(p => (p.X, p.Y)));
                    }

                    loops.Add([.. points]);
                }

                var (x, y) = (-normal.X / normal.Z, -normal.Y / normal.Z);
                faces.Add(new Face(origin.Z - x * origin.X - y * origin.Y, x, y, loops));
                return loops.Count > 0;
            default:
                return false;
        }
    }

    /// <summary>Points along a curve, both ends included. Null for one that is not a line or an arc.</summary>
    private static List<Vector>? Points(PrimitiveDef? curve)
    {
        if (curve?.Members is not { } members)
            return null;
        switch (Last(curve.Type))
        {
            case "Line":
                return Ends(members, "GetEndPoint") is ({ } from, { } to) && Point(from) is { } a && Point(to) is { } b ? [a, b] : null;
            case "Arc":
                if (Ends(members, "GetEndParameter") is not ({ AsDouble: { } start }, { AsDouble: { } end }) || At(members, "Center") is not { } center
                    || members.GetValueOrDefault("Radius")?.AsDouble is not { } radius || At(members, "XDirection") is not { } u || At(members, "YDirection") is not { } v)
                    return null;
                var steps = Math.Clamp((int)Math.Ceiling(Math.Abs(end - start) / 0.1), 1, 100);
                return Enumerable.Range(0, steps + 1).Select(i => start + (end - start) * i / steps)
                    .Select(t => center + u * (radius * Math.Cos(t)) + v * (radius * Math.Sin(t))).ToList();
            default:
                return null;
        }
    }

    private static (ValueNode?, ValueNode?) Ends(Dictionary<string, ValueNode> members, string name) =>
        members.GetValueOrDefault(name)?.Entries is { } ends ? (ends.GetValueOrDefault("0"), ends.GetValueOrDefault("1")) : (null, null);

    private static Vector? At(Dictionary<string, ValueNode> members, string name) => Point(members.GetValueOrDefault(name));

    private static Vector? Point(ValueNode? value) =>
        value?.Members is { } p && p.GetValueOrDefault("X")?.AsDouble is { } x && p.GetValueOrDefault("Y")?.AsDouble is { } y
        && p.GetValueOrDefault("Z")?.AsDouble is { } z ? new Vector(x, y, z) : null;

    /// <summary>From the coordinates of the shape to those of the model, for a point (true) or a direction. Null when the placement is incomplete.</summary>
    private static Func<Vector, bool, Vector>? Place(TransformDef? placement)
    {
        if (placement is null)
            return (p, _) => p;
        if (placement is not { Origin: { } o, BasisX: { } x, BasisY: { } y, BasisZ: { } z })
            return null;
        var (origin, bx, by, bz) = (Of(o), Of(x), Of(y), Of(z));
        return (p, point) => bx * p.X + by * p.Y + bz * p.Z + (point ? origin : default);

        static Vector Of(PointDef p) => new(p.X, p.Y, p.Z);
    }

    private static string? Last(string? type) => type?[(type.LastIndexOf('.') + 1)..];

    private readonly record struct Vector(double X, double Y, double Z)
    {
        public static Vector operator +(Vector a, Vector b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        public static Vector operator *(Vector a, double by) => new(a.X * by, a.Y * by, a.Z * by);
    }
}
