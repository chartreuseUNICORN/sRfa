namespace sRvt.Explorer.Shapes;

/// <summary>Turns a captured shape into triangles and lines, without Revit.</summary>
/// <remarks>
/// A capture holds the exact faces of a solid and no triangles, except where Revit has only those or the exact form is
/// known not to rebuild. A part that cannot be drawn is left out, or stood in for, and counted in
/// <see cref="ShapeMesh.Problems"/>; it never stops the rest.
/// </remarks>
internal static class ShapeMesher
{
    /// <summary>Whether there is anything to draw. A summary has only measures.</summary>
    public static bool CanDraw(GeometryBlob shape) => shape.Solids?.Count > 0 || shape.Meshes?.Count > 0 || shape.Primitives?.Count > 0;

    /// <summary>
    /// A shape without the size that Revit measured is drawn again more closely, as small curved parts of a large shape can
    /// need that. The result is kept if it has the size.
    /// </summary>
    public static ShapeMesh Mesh(GeometryBlob shape)
    {
        var first = Mesh(shape, 1);
        if (!first.IsOff || !shape.Solids.Exists(s => s.Fallback is null && s.Edges.Exists(e => e.Curve is { } c && Recorded.Of(c).Type != "Line"))) return first;
        // A closer drawing has about as many times more triangles, which must not keep anyone waiting.
        for (var closer = 4; closer <= 16 && first.Triangles.Count / 3 * closer <= MostTriangles; closer *= 4)
        {
            if (Mesh(shape, closer) is { IsOff: false } right && right.Rough <= first.Rough) return right;
        }

        return first;
    }

    private static ShapeMesh Mesh(GeometryBlob shape, int closer)
    {
        var mesh = new MeshBuilder();
        foreach (var solid in shape.Solids ?? []) Add(mesh, solid, new Fineness(Precision).Closer(closer));
        foreach (var triangles in shape.Meshes ?? []) Add(mesh, triangles, outlined: true);
        foreach (var primitive in shape.Primitives ?? [])
        {
            if (Recorded.Of(primitive) is { Type: "Point" } point) Try(mesh, () => Cross(mesh, point.NeedPoint("Coord"), SizeOf(shape) * 0.02));
            else Try(mesh, () => mesh.Line(CurveForm.Of(Recorded.Of(primitive)).Sample(new Fineness(SizeOf(shape) * Precision))));
        }

        var made = mesh.Build();
        // Revit measures the solids only.
        if (shape.Solids is not { Count: > 0 } || shape.Meshes is { Count: > 0 } || shape.Summary is not { } summary) return made;
        // An open shell encloses nothing, so what its volume is depends on where it is measured from.
        var closed = shape.Solids.TrueForAll(s => s.Kind == BRepKinds.Solid);
        if (!(closed && Far(Math.Abs(made.Volume()), Math.Abs(summary.Volume))) && !Far(made.Area(), summary.SurfaceArea)) return made;
        mesh.Problem("The volume or area of the drawing is more than 2 % from what Revit measured.");
        return mesh.Build(isOff: true);
    }

    /// <summary>Sides of 32-gons take 0.6 % off a cylinder. A measure of 0 is one that the capture does not have.</summary>
    private static bool Far(double drawn, double measured) => measured > 0 && Math.Abs(drawn - measured) > 0.02 * measured + 1e-4;

    /// <summary>A point, as three short lines.</summary>
    private static void Cross(MeshBuilder mesh, Vec at, double size)
    {
        foreach (var way in new[] { new Vec(size, 0, 0), new Vec(0, size, 0), new Vec(0, 0, size) }) mesh.Line([at - way, at + way]);
    }

    /// <summary>How far triangles may be from the shape, as a part of its size.</summary>
    private const double Precision = 0.001;

    /// <summary>In a shape that is drawn again only for its size.</summary>
    private const int MostTriangles = 150_000;

    private static double SizeOf(GeometryBlob shape) =>
        shape.Summary is { BoundingBoxMin: { } low, BoundingBoxMax: { } high } && To(low).DistanceTo(To(high)) is > 0 and var size && double.IsFinite(size) ? size : 10;

    private static Vec To(PointDef point) => new(point.X, point.Y, point.Z);

    /// <param name="wanted">Its distance is a part of the size of the solid.</param>
    private static void Add(MeshBuilder mesh, BRepDef solid, Fineness wanted)
    {
        if (solid.Fallback is { } fallback)
        {
            Add(mesh, fallback, outlined: true);
            return;
        }

        // Rough at first, only to find the size.
        var forms = new Dictionary<int, CurveForm>();
        foreach (var edge in solid.Edges)
        {
            Try(mesh, () => forms[edge.Id] = edge.Curve is { } curve ? CurveForm.Of(Recorded.Of(curve)) : throw new NotDrawnException("The capture has an edge without a curve."));
        }

        var ends = forms.Values.SelectMany(f => new[] { f.At(f.Start), f.At((f.Start + f.End) / 2), f.At(f.End) }).Where(p => p.IsFinite).ToList();
        if (ends.Count == 0 && solid.Faces.TrueForAll(f => f.Mesh is null)) return;
        var size = ends.Count == 0 ? 1 : new Vec(ends.Max(p => p.X) - ends.Min(p => p.X), ends.Max(p => p.Y) - ends.Min(p => p.Y), ends.Max(p => p.Z) - ends.Min(p => p.Z)).Length;
        var fineness = wanted with { Distance = Math.Max(size * wanted.Distance, Fineness.Least) };

        // Each edge is cut up once, for both of its faces.
        var edges = new Dictionary<int, List<Vec>>();
        foreach (var (id, form) in forms)
        {
            var points = form.Sample(fineness);
            if (points.TrueForAll(p => p.IsFinite)) edges[id] = points;
            else mesh.Problem("An edge has points that are not numbers.");
        }

        var faces = new MeshBuilder[solid.Faces.Count];
        var waiting = Enumerable.Range(0, faces.Length).ToList();
        for (var closer = 4; ; closer *= 4)
        {
            Parallel.ForEach(waiting, i =>
            {
                var face = solid.Faces[i];
                var part = new MeshBuilder();
                if (face.Mesh is { } own) Add(part, own, outlined: false);
                else Try(part, () => Add(part, face, edges, fineness));
                faces[i] = part;
            });

            // The boundary of a part that is thinner than the drawing is close, such as the wall of a pipe, can cross itself.
            // Its edges are then cut up more closely, and all faces that have one of them are drawn again.
            var curved = Used(waiting.Where(i => faces[i].Rough > 0)).Where(id => edges[id].Count > 2).ToHashSet();
            if (closer > 16 || curved.Count == 0) break;
            var close = fineness.Closer(closer);
            close = close with { Distance = Math.Max(close.Distance, Fineness.Least) };
            foreach (var id in curved) edges[id] = forms[id].Sample(close);
            waiting = Enumerable.Range(0, faces.Length).Where(i => Used([i]).Any(curved.Contains)).ToList();
        }

        foreach (var points in edges.Values) mesh.Line(points);
        foreach (var part in faces) mesh.Append(part);

        IEnumerable<int> Used(IEnumerable<int> of) => of.SelectMany(i => solid.Faces[i].Loops).SelectMany(l => l.CoEdges).Select(c => c.EdgeId).Where(edges.ContainsKey);
    }

    private static void Add(MeshBuilder mesh, FaceDef face, Dictionary<int, List<Vec>> edges, Fineness fineness)
    {
        var loops = face.Loops.Select(l => Chain(l, edges)).Where(l => l.Count > 1).ToList();
        if (loops.Count == 0) throw new NotDrawnException("The capture has a face without a boundary.");
        var mark = mesh.Mark();
        try
        {
            if (face.Surface is not { } surface) throw new NotDrawnException("The capture has a face without a surface.");
            var along = Recorded.Of(surface).Flag("OrientationMatchesParametricOrientation") ?? true;
            var type = Recorded.Of(surface).Type;
            switch (FaceMesher.Add(mesh, SurfaceForm.Of(surface), loops, along == face.OrientationMatchesSurface, fineness))
            {
                case FaceMesher.Quality.Rough: mesh.RoughFace($"A face is drawn roughly, because its boundary crosses itself ({type})."); break;
                case FaceMesher.Quality.Between: mesh.Problem($"A face is drawn between its edges, as they are not on its surface ({type})."); break;
            }
        }
        catch (NotDrawnException problem)
        {
            // Flat across its boundary is nearer to the truth than a hole.
            mesh.Reset(mark);
            FaceMesher.Add(mesh, [Across(loops)], loops, true, fineness with { Distance = double.PositiveInfinity });
            var type = face.Surface is { } of ? Recorded.Of(of).Type : "";
            mesh.Problem($"A face is drawn flat. {problem.Message}{(problem.Message.Contains(type, StringComparison.Ordinal) ? "" : $" ({type})")}");
        }
    }

    /// <summary>The points of a loop in its direction, each once.</summary>
    private static List<Vec> Chain(LoopDef loop, Dictionary<int, List<Vec>> edges)
    {
        var points = new List<Vec>();
        foreach (var use in loop.CoEdges)
        {
            if (!edges.TryGetValue(use.EdgeId, out var edge)) throw new NotDrawnException("An edge of a face could not be drawn.");
            foreach (var point in use.Reversed ? edge.AsEnumerable().Reverse() : edge)
            {
                if (points.Count == 0 || points[^1].DistanceTo(point) > SurfaceForm.Tiny) points.Add(point);
            }
        }

        while (points.Count > 1 && points[^1].DistanceTo(points[0]) <= SurfaceForm.Tiny) points.RemoveAt(points.Count - 1);
        return points;
    }

    /// <summary>The plane that is nearest to facing the way the longest loop does.</summary>
    private static SurfaceForm Across(List<List<Vec>> loops)
    {
        var normals = loops.Select(l => l.Select((p, i) => (p - l[0]).Cross(l[(i + 1) % l.Count] - l[0])).Aggregate(Vec.Zero, (a, b) => a + b)).ToList();
        var normal = normals.MaxBy(n => n.Length);
        if (normal.Length < 1e-12) throw new NotDrawnException("A face has no size.");
        return new SurfaceForm.Flat(loops[0][0], normal, null);
    }

    private static void Try(MeshBuilder mesh, Action draw)
    {
        try
        {
            draw();
        }
        catch (NotDrawnException problem)
        {
            mesh.Problem(problem.Message);
        }
    }

    // ---- triangles that the capture has ----

    /// <param name="outlined">Whether to draw a line where two triangles meet at an angle, or none meets.</param>
    private static void Add(MeshBuilder mesh, MeshDef source, bool outlined)
    {
        var points = source.Vertices.Select(To).ToList();
        var sides = new Dictionary<(Vec, Vec), Vec>();
        for (var i = 0; i + 2 < source.Triangles.Count; i += 3)
        {
            int a = source.Triangles[i], b = source.Triangles[i + 1], c = source.Triangles[i + 2];
            if (Math.Min(a, Math.Min(b, c)) < 0 || Math.Max(a, Math.Max(b, c)) >= points.Count)
            {
                mesh.Problem("A triangle has a corner that is not in the capture.");
                continue;
            }

            var normal = (points[b] - points[a]).Cross(points[c] - points[a]).Unit();
            if (normal == Vec.Zero) continue;
            var first = mesh.Count;
            foreach (var corner in new[] { a, b, c }) mesh.Vertex(points[corner], normal);
            mesh.Triangle(first, first + 1, first + 2);
            foreach (var (from, to) in new[] { (a, b), (b, c), (c, a) }) sides[(points[from], points[to])] = normal;
        }

        if (!outlined) return;
        foreach (var ((from, to), normal) in sides)
        {
            var across = sides.TryGetValue((to, from), out var other);
            // Of the two directions of a side, one draws it.
            if (!across || (normal.AngleTo(other) > 0.5 && (from.X, from.Y, from.Z).CompareTo((to.X, to.Y, to.Z)) < 0)) mesh.Line([from, to]);
        }
    }
}
