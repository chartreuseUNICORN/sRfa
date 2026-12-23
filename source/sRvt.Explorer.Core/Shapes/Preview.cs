namespace sRvt.Explorer.Shapes;

/// <summary>What the 3D view draws: shapes in their places, as one list of numbers each for a graphics card.</summary>
/// <remarks>
/// Points are from <see cref="Center"/>, because a graphics card has single precision and a model can lie miles from its
/// origin. Z is up, as in Revit.
/// </remarks>
internal sealed class Preview
{
    /// <summary>In model coordinates, in feet; of a shape alone, in its own.</summary>
    public required double[] Center { get; init; }

    /// <summary>The size along X, Y and Z, in feet.</summary>
    public required double[] Size { get; init; }

    /// <summary>x, y, z for each corner of a triangle.</summary>
    public required float[] Points { get; init; }

    /// <summary>As many as <see cref="Points"/>.</summary>
    public required float[] Normals { get; init; }

    public required int[] Triangles { get; init; }

    /// <summary>x, y, z for both ends of each piece of an edge or curve.</summary>
    public required float[] Lines { get; init; }

    /// <summary>The hash of each shape that is drawn, and the number that it has among the shapes of the object.</summary>
    public required IReadOnlyList<PreviewShape> Shapes { get; init; }

    /// <summary>What can be pointed at, in the order of <see cref="Shapes"/>.</summary>
    public required IReadOnlyList<PreviewPart> Parts { get; init; }

    /// <summary>What is missing or only roughly right.</summary>
    public required IReadOnlyList<PreviewProblem> Problems { get; init; }

    /// <summary>The shapes of an object, where they are in the model. Null when none of them can be drawn.</summary>
    /// <param name="read">Gives a shape by its hash, or null.</param>
    public static Preview? Of(NodeGeometry geometry, Func<string, GeometryBlob?> read)
    {
        var meshes = new Dictionary<string, ShapeMesh?>(StringComparer.Ordinal);
        var placed = new List<(ShapeMesh Mesh, Placement Place, PreviewShape Shape)>();
        var problems = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (one, i) in geometry.Shapes.Select((s, i) => (s, i)))
        {
            if (one.Shape is not { } hash) continue;
            if (!meshes.TryGetValue(hash, out var mesh))
                meshes[hash] = mesh = read(hash) is { } blob && ShapeMesher.CanDraw(blob) ? ShapeMesher.Mesh(blob) : null;
            if (mesh is not null && Placement.Of(one.Placement) is { } place) placed.Add((mesh, place, new PreviewShape(hash, i)));
            else problems["A shape has nothing to draw in this capture."] = problems.GetValueOrDefault("A shape has nothing to draw in this capture.") + 1;
        }

        return Build(placed, problems);
    }

    /// <summary>A shape by itself. Null when it cannot be drawn.</summary>
    /// <param name="hash">Its own.</param>
    public static Preview? Of(GeometryBlob shape, string hash) => ShapeMesher.CanDraw(shape) ? Build([(ShapeMesher.Mesh(shape), Placement.None, new PreviewShape(hash, 0))], []) : null;

    private static Preview? Build(List<(ShapeMesh Mesh, Placement Place, PreviewShape Shape)> placed, Dictionary<string, int> problems)
    {
        if (placed.Count == 0) return null;
        foreach (var (text, count) in placed.SelectMany(p => p.Mesh.Problems)) problems[text] = problems.GetValueOrDefault(text) + count;

        List<Vec> points = [], normals = [], lines = [];
        var triangles = new List<int>();
        var parts = new List<PreviewPart>();
        foreach (var ((mesh, place, _), shape) in placed.Select((p, i) => (p, i)))
        {
            var (first, firstTriangle) = (points.Count, triangles.Count / 3);
            points.AddRange(mesh.Vertices.Select(place.Point));
            normals.AddRange(mesh.Normals.Select(place.Normal));
            for (var i = 0; i < mesh.Triangles.Count; i += 3)
            {
                // A mirrored shape would otherwise have its triangles facing in.
                triangles.Add(first + mesh.Triangles[i]);
                triangles.Add(first + mesh.Triangles[place.Mirrored ? i + 2 : i + 1]);
                triangles.Add(first + mesh.Triangles[place.Mirrored ? i + 1 : i + 2]);
            }

            // Where each chain of points starts among the pieces.
            var starts = new List<int>();
            foreach (var line in mesh.Lines)
            {
                starts.Add(lines.Count / 2);
                for (var i = 1; i < line.Count; i++) lines.AddRange([place.Point(line[i - 1]), place.Point(line[i])]);
            }

            starts.Add(lines.Count / 2);
            foreach (var part in mesh.Parts)
            {
                var (from, lineFrom) = (firstTriangle + part.FirstTriangle, starts[part.FirstLine]);
                var pieces = starts[part.FirstLine + part.Lines] - lineFrom;
                var size = part.Kind is "edge" or "curve"
                    ? Enumerable.Range(lineFrom, pieces).Sum(i => lines[2 * i].DistanceTo(lines[2 * i + 1]))
                    : Enumerable.Range(from, part.Triangles).Sum(i => (points[triangles[3 * i + 1]] - points[triangles[3 * i]]).Cross(points[triangles[3 * i + 2]] - points[triangles[3 * i]]).Length) / 2;
                parts.Add(new PreviewPart(shape, part.Kind, part.Path, part.Type, size, [from, part.Triangles], [lineFrom, pieces], part.Problem));
            }
        }

        var all = points.Concat(lines).ToList();
        var (low, high) = (new Vec(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity), new Vec(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity));
        foreach (var p in all)
        {
            low = new Vec(Math.Min(low.X, p.X), Math.Min(low.Y, p.Y), Math.Min(low.Z, p.Z));
            high = new Vec(Math.Max(high.X, p.X), Math.Max(high.Y, p.Y), Math.Max(high.Z, p.Z));
        }

        if (all.Count == 0) (low, high) = (Vec.Zero, Vec.Zero);
        var center = (low + high) * 0.5;
        return new Preview
        {
            Center = [center.X, center.Y, center.Z], Size = [high.X - low.X, high.Y - low.Y, high.Z - low.Z],
            Points = Pack(points, center), Normals = Pack(normals, Vec.Zero), Triangles = [.. triangles], Lines = Pack(lines, center),
            Shapes = placed.Select(p => p.Shape).ToList(), Parts = parts,
            Problems = problems.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new PreviewProblem(p.Key, p.Value)).ToList()
        };
    }

    private static float[] Pack(List<Vec> points, Vec from)
    {
        var packed = new float[points.Count * 3];
        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i] - from;
            // To about the thickness of a hair, which also keeps the text short.
            (packed[3 * i], packed[3 * i + 1], packed[3 * i + 2]) = (Round(p.X), Round(p.Y), Round(p.Z));
        }

        return packed;

        static float Round(double value) => (float)Math.Round(value, 4);
    }

    /// <summary>A recorded transform.</summary>
    private readonly record struct Placement(Vec Origin, Vec X, Vec Y, Vec Z)
    {
        public static readonly Placement None = new(Vec.Zero, new Vec(1, 0, 0), new Vec(0, 1, 0), new Vec(0, 0, 1));

        public bool Mirrored => X.Cross(Y).Dot(Z) < 0;

        /// <summary>Null when a part of it is missing or not a number.</summary>
        public static Placement? Of(TransformDef? transform)
        {
            if (transform is not { Origin: { } o, BasisX: { } x, BasisY: { } y, BasisZ: { } z }) return null;
            var place = new Placement(To(o), To(x), To(y), To(z));
            return place.Origin.IsFinite && place.X.IsFinite && place.Y.IsFinite && place.Z.IsFinite ? place : null;

            static Vec To(PointDef p) => new(p.X, p.Y, p.Z);
        }

        public Vec Point(Vec p) => Origin + X * p.X + Y * p.Y + Z * p.Z;

        /// <summary>Stays at a right angle to the surface, also where the transform stretches it.</summary>
        public Vec Normal(Vec n) => ((Y.Cross(Z) * n.X + Z.Cross(X) * n.Y + X.Cross(Y) * n.Z) * (Mirrored ? -1 : 1)).Unit();
    }
}

/// <param name="Number">Among the shapes of the object, from 0.</param>
internal sealed record PreviewShape(string Hash, int Number);

/// <summary>A solid, face, edge, mesh or curve in the picture.</summary>
/// <param name="Shape">An index in <see cref="Preview.Shapes"/>.</param>
/// <param name="Path">Where it is in the JSON of the shape.</param>
/// <param name="Size">The area that is drawn, in square feet, or the length of an edge or curve, in feet.</param>
/// <param name="Triangles">The first and how many.</param>
/// <param name="Lines">The first piece and how many.</param>
/// <param name="Problem">Why it is missing or not exact.</param>
internal sealed record PreviewPart(int Shape, string Kind, IReadOnlyList<object> Path, string? Type, double Size, int[] Triangles, int[] Lines, string? Problem);

/// <param name="Text">For the user.</param>
/// <param name="Count">How often it happened.</param>
internal sealed record PreviewProblem(string Text, int Count);
