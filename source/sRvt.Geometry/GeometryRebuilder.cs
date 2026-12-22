using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Reflection;
using sRvt.Reflection.Binding;

namespace sRvt.Geometry;

/// <summary>How a recorded shape became Revit geometry.</summary>
public enum RebuildRoute
{
    /// <summary>From its exact description.</summary>
    Exact,

    /// <summary>From recorded triangles, or for a curve from recorded points. <see cref="RebuiltShape.Reason"/> says why.</summary>
    Mesh,

    /// <summary>Not at all. <see cref="RebuiltShape.Reason"/> says why.</summary>
    Failed
}

/// <summary>What one solid, mesh or primitive was rebuilt as.</summary>
public sealed class RebuiltShape
{
    internal RebuiltShape(RebuildRoute route, string? reason, IReadOnlyList<GeometryObject> objects, bool converted = false, string? unproven = null, bool materialsLost = false)
    {
        MaterialsLost = materialsLost;
        Unproven = unproven;
        Route = route;
        Reason = reason;
        Objects = objects;
        Converted = converted;
    }

    /// <summary>What it was rebuilt from.</summary>
    public RebuildRoute Route { get; }

    /// <summary>Why the route is not <see cref="RebuildRoute.Exact"/>; null when it is.</summary>
    public string? Reason { get; }

    /// <summary>Empty when it failed. A mesh route can give a solid, a mesh or both.</summary>
    public IReadOnlyList<GeometryObject> Objects { get; }

    /// <summary>True when an exact rebuild needed equivalent curves of another type (Hermite splines as B-splines).</summary>
    public bool Converted { get; }

    /// <summary>
    /// What of its curves and surfaces could not be confirmed by reading them back, such as a member
    /// that was lost when it was recorded. Null when there is nothing.
    /// </summary>
    public string? Unproven { get; }

    /// <summary>
    /// True when its faces have different materials and it was rebuilt from triangles, which cannot be
    /// traced to the faces. It then has none.
    /// </summary>
    public bool MaterialsLost { get; }
}

/// <summary>What a blob was rebuilt as: solids first, then meshes, then primitives, each in the blob's order.</summary>
public sealed class RebuiltGeometry
{
    internal RebuiltGeometry(IReadOnlyList<RebuiltShape> shapes)
    {
        Shapes = shapes;
    }

    /// <summary>One per solid, mesh and primitive of the blob.</summary>
    public IReadOnlyList<RebuiltShape> Shapes { get; }

    /// <summary>Every object of every shape.</summary>
    public IEnumerable<GeometryObject> Objects => Shapes.SelectMany(s => s.Objects);
}

/// <summary>
/// Turns recorded geometry back into Revit geometry, with no source model and no transaction.
/// Nothing here throws for what a record contains: a malformed or unbuildable one is reported in
/// <see cref="RebuiltShape.Reason"/>. Not thread-safe.
/// </summary>
/// <remarks>
/// A solid is built in this order, until one works: exactly, from its curves and surfaces as
/// recorded; exactly, with curves converted to an equivalent type where the catalog has a
/// conversion; from the triangles of its faces. A B-rep carries a <see cref="BRepDef.Fallback"/> only
/// when its exact form was found not to give the shape, so then those triangles are used at once.
/// </remarks>
public sealed class GeometryRebuilder
{
    private readonly PrimitiveCodec _codec;
    private readonly bool _exceptionMessages;

    /// <summary>One can rebuild any number of shapes. What it makes of one does not depend on the others.</summary>
    public GeometryRebuilder() : this(exceptionMessages: true)
    {
    }

    /// <param name="exceptionMessages">See <see cref="GeometryReadOptions.ExceptionMessages"/>.</param>
    internal GeometryRebuilder(bool exceptionMessages)
    {
        _codec = new PrimitiveCodec(exceptionMessages);
        _exceptionMessages = exceptionMessages;
    }

    /// <summary>
    /// For every primitive type met so far: the factory that recreated it and how often, or why none
    /// did. A primitive recreated for two routes counts twice.
    /// </summary>
    public IReadOnlyDictionary<string, BindingTally> Bindings => _codec.Tallies;

    /// <summary>Receives the time of recreating curves and surfaces, as <see cref="GeometryStages.RebuildCreate"/>. Null measures nothing.</summary>
    internal GeometryStages? Stages { get; set; }

    /// <summary>What the binder did, for a profile.</summary>
    internal BinderCounts Counts
    {
        get => _codec.Counts;
        set => _codec.Counts = value;
    }

    /// <summary>
    /// For the rebuild test of <see cref="GeometryReader"/>: the result of creating a record, by the record
    /// itself (the same <see cref="PrimitiveDef"/> or NURBS <see cref="ValueNode"/>), when the reader already
    /// created it from that record unchanged; null when it did not. The binder's result depends on the record
    /// alone, and the builder copies every curve and surface it is given, so the object can serve again.
    /// </summary>
    internal Func<object, BindingResult?>? Known { get; set; }

    private BindingResult Create(PrimitiveDef primitive, bool converted = false)
    {
        if (!converted && Known?.Invoke(primitive) is { } known)
            return Reused(known);
        using (GeometryStages.Enter(Stages, GeometryStages.RebuildCreate))
            return _codec.Create(primitive, converted);
    }

    private BindingResult Create(ValueNode node)
    {
        if (Known?.Invoke(node) is { } known)
            return Reused(known);
        using (GeometryStages.Enter(Stages, GeometryStages.RebuildCreate))
            return _codec.Create(node);
    }

    private BindingResult Reused(BindingResult known)
    {
        Stages?.CreateReused();
        return known;
    }

    /// <summary>Rebuild a blob and put it in place.</summary>
    /// <param name="blob">The recorded geometry.</param>
    /// <param name="placement">Null leaves it in the shape's own coordinates.</param>
    /// <param name="faceMaterials">
    /// Material ids in the form of <see cref="PlacedShape.FaceMaterials"/>: one for every face, or
    /// one per face and mesh; a null entry is no material. See <see cref="GeometryImporter.FaceMaterialIds"/>.
    /// </param>
    public RebuiltGeometry Rebuild(GeometryBlob blob, TransformDef? placement = null, IReadOnlyList<ElementId?>? faceMaterials = null)
    {
        if (blob is null) throw new ArgumentNullException(nameof(blob));

        var shapes = new List<RebuiltShape>();
        var next = 0;
        foreach (var solid in blob.Solids)
        {
            var count = solid?.Faces?.Count ?? 0;
            shapes.Add(solid is null ? Failed("The solid is null.") : Rebuild(solid, Materials(next, count)));
            next += count;
        }

        foreach (var mesh in blob.Meshes)
        {
            var materials = Materials(next++, 1);
            shapes.Add(Attempt(() => FromTriangles(mesh, closed: false, materials, reason: null)));
        }

        foreach (var primitive in blob.Primitives)
            shapes.Add(Attempt(() => FromPrimitive(primitive)));

        if (placement is null)
            return new RebuiltGeometry(shapes);

        Transform transform;
        try
        {
            transform = GeometryReader.ToTransform(placement);
        }
        catch (ArgumentException exception)
        {
            return new RebuiltGeometry(shapes.Select(_ => Failed(exception.Message)).ToList());
        }

        return new RebuiltGeometry(shapes
            .Select(s => Attempt(() => new RebuiltShape(s.Route, s.Reason, s.Objects.Select(o => Place(o, transform)).ToList(), s.Converted, s.Unproven, s.MaterialsLost)))
            .ToList());

        IReadOnlyList<ElementId?>? Materials(int start, int count) =>
            faceMaterials is null || faceMaterials.Count <= 1 ? faceMaterials : faceMaterials.Skip(start).Take(count).ToList();
    }

    /// <summary>Rebuild one solid or open shell in its own coordinates.</summary>
    /// <param name="brep">The recorded solid.</param>
    /// <param name="faceMaterials">One material id for every face, or one per face.</param>
    public RebuiltShape Rebuild(BRepDef brep, IReadOnlyList<ElementId?>? faceMaterials = null)
    {
        if (brep is null) throw new ArgumentNullException(nameof(brep));

        string reason;
        if (brep.Fallback is not null)
        {
            reason = "Its exact form was found not to give this shape when it was recorded.";
        }
        else
        {
            var exact = Attempt(() => Exact(brep, faceMaterials, converted: false));
            if (exact.Route == RebuildRoute.Exact)
                return exact;

            reason = exact.Reason!;
            if (brep.Edges?.Exists(e => e?.Curve is not null && _codec.HasConversion(e.Curve)) == true)
            {
                var converted = Attempt(() => Exact(brep, faceMaterials, converted: true));
                if (converted.Route == RebuildRoute.Exact)
                    return converted;
                reason += " With converted curves: " + converted.Reason;
            }
        }

        var triangles = brep.Fallback ?? (brep.Faces?.Count > 0 && brep.Faces.TrueForAll(f => f?.Mesh is not null)
            ? Merge(brep.Faces.Select(f => f.Mesh!))
            : null);
        if (triangles is null)
            return Failed(reason + " There are no triangles to fall back on.");
        if (brep.IsVoid == true)
            reason += " It is a void, which triangles give as an ordinary solid.";

        var mesh = Attempt(() => FromTriangles(triangles, brep.Kind == BRepKinds.Solid, faceMaterials, reason));
        return mesh.Route == RebuildRoute.Failed ? Failed(reason + " " + mesh.Reason) : mesh;
    }

    // ---------------------------------------------------------------- exact

    private RebuiltShape Exact(BRepDef brep, IReadOnlyList<ElementId?>? faceMaterials, bool converted)
    {
        if (brep.Edges is null || brep.Faces is null || brep.Faces.Count == 0)
            return Failed("The B-rep has no faces or no edge list.");
        if (brep.Kind is not (BRepKinds.Solid or BRepKinds.OpenShell))
            return Failed($"'{brep.Kind}' is not a kind of B-rep.");

        // The builder takes a solid turned inside out only as a void.
        using var builder = new BRepBuilder(brep.Kind == BRepKinds.OpenShell ? BRepType.OpenShell
            : brep.IsVoid == true ? BRepType.Void : BRepType.Solid);
        // Family content has edges below Revit's short-curve tolerance. Must come before any geometry.
        builder.SetAllowShortEdges();

        // Everything the builder is given, held until it has finished: see Held.
        var given = new List<object>();
        var doubts = new SortedSet<string>(StringComparer.Ordinal);
        var edges = new Dictionary<int, BRepBuilderGeometryId>();
        for (var i = 0; i < brep.Edges.Count; i++)
        {
            if (brep.Edges[i]?.Curve is not { } curve)
                return Failed($"Edge {i} has no curve.");
            if (edges.ContainsKey(brep.Edges[i].Id))
                return Failed($"Edge id {brep.Edges[i].Id} is used twice.");

            var created = Create(curve, converted);
            if (created.Value is not Curve edge)
                return Failed($"The curve of edge {i}: {created.Problem ?? "it is not a curve."}");
            if (created.Unproven is not null)
                doubts.Add(created.Unproven);
            var geometry = BRepBuilderEdgeGeometry.Create(edge);
            given.Add(edge);
            given.Add(geometry);
            edges.Add(brep.Edges[i].Id, builder.AddEdge(geometry));
        }

        var order = brep.BuildOrder ?? Enumerable.Range(0, brep.Faces.Count).ToList();
        if (!order.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, brep.Faces.Count)))
            return Failed("The build order does not name each face once.");

        foreach (var i in order)
        {
            var face = brep.Faces[i];
            if (face?.Surface is null || face.Loops is null)
                return Failed($"Face {i} has no surface or no loops.");
            if (Surface(face.Surface, doubts, out var flipped, out var problem) is not { } surface)
                return Failed($"The surface of face {i}: {problem}");

            given.Add(surface);
            var faceId = builder.AddFace(surface, face.OrientationMatchesSurface == flipped);
            given.Add(faceId);
            if (faceMaterials is { Count: > 0 } && faceMaterials[faceMaterials.Count == 1 ? 0 : i] is { } material)
                builder.SetFaceMaterialId(faceId, material);

            foreach (var loop in face.Loops)
            {
                if (loop?.CoEdges is null || loop.CoEdges.Contains(null!))
                    return Failed($"Face {i} has an incomplete loop.");

                var loopId = builder.AddLoop(faceId);
                given.Add(loopId);
                foreach (var use in loop.CoEdges)
                {
                    if (!edges.TryGetValue(use.EdgeId, out var edgeId))
                        return Failed($"Face {i} uses edge {use.EdgeId}, which does not exist.");
                    builder.AddCoEdge(loopId, edgeId, use.Reversed);
                }

                builder.FinishLoop(loopId);
            }

            builder.FinishFace(faceId);
        }

        var outcome = builder.Finish();
        GC.KeepAlive(given);
        GC.KeepAlive(edges);
        if (outcome != BRepBuilderOutcome.Success || !builder.IsResultAvailable())
            return Failed($"BRepBuilder finished with {outcome}.");

        // The type asked for does not settle which side is the inside, so the result is checked.
        var result = builder.GetResult();
        return RebuildCheck.IsInsideOut(brep, Held.Call(result, s => s.Volume))
            ? Failed("It comes out inside out.")
            : new RebuiltShape(RebuildRoute.Exact, null, new[] { result }, converted, doubts.Count == 0 ? null : string.Join("; ", doubts.Take(3)));
    }

    /// <param name="recorded">The surface to recreate.</param>
    /// <param name="doubts">Receives what reading it back could not confirm.</param>
    /// <param name="flipped">The created surface's normal opposes the recorded one's.</param>
    /// <param name="problem">Why there is no result.</param>
    private BRepBuilderSurfaceGeometry? Surface(PrimitiveDef recorded, ISet<string> doubts, out bool flipped, out string? problem)
    {
        flipped = false;
        if (recorded.Members is null)
        {
            problem = "it has no members.";
            return null;
        }

        if (recorded.Members.TryGetValue(GeometryCatalog.NurbsMember, out var nurbs))
        {
            var created = Create(nurbs);
            problem = created.Problem ?? "its NURBS form is something else.";
            if (created.Value is not NurbsSurfaceData data)
                return null;
            if (created.Unproven is not null)
                doubts.Add(created.Unproven);

            var weights = data.GetWeights();
            var geometry = weights is null || weights.Count == 0
                ? BRepBuilderSurfaceGeometry.CreateNURBSSurface(data.DegreeU, data.DegreeV, data.GetKnotsU(), data.GetKnotsV(),
                    data.GetControlPoints(), data.ReverseOrientation, null)
                : BRepBuilderSurfaceGeometry.CreateNURBSSurface(data.DegreeU, data.DegreeV, data.GetKnotsU(), data.GetKnotsV(),
                    data.GetControlPoints(), weights, data.ReverseOrientation, null);
            GC.KeepAlive(data);
            return geometry;
        }

        var result = Create(recorded);
        problem = result.Problem ?? "it is not a surface.";
        if (result.Value is not Surface surface)
            return null;
        if (result.Unproven is not null)
            doubts.Add(result.Unproven);

        flipped = result.Record!.Members!.TryGetValue(GeometryCatalog.OrientationMember, out var matches) && matches.AsBool is { } wanted &&
                  wanted != surface.OrientationMatchesParametricOrientation;
        return Held.Call(surface, s => BRepBuilderSurfaceGeometry.Create(s, null));
    }

    // ---------------------------------------------------------------- approximations

    /// <param name="mesh">The triangles.</param>
    /// <param name="closed">They bound a solid.</param>
    /// <param name="materials">As everywhere; kept only when it is one material, else see <see cref="RebuiltShape.MaterialsLost"/>.</param>
    /// <param name="reason">Why triangles are used; null when the recorded thing is a mesh.</param>
    private static RebuiltShape FromTriangles(MeshDef mesh, bool closed, IReadOnlyList<ElementId?>? materials, string? reason)
    {
        if (mesh?.Vertices is null || mesh.Triangles is null || mesh.Triangles.Count == 0 || mesh.Triangles.Count % 3 != 0 ||
            mesh.Triangles.Exists(i => i < 0 || i >= mesh.Vertices.Count) || mesh.Vertices.Contains(null!))
            return Failed("The mesh is empty or malformed.");

        // A triangle is not traced to its face, so only a material all faces share can be kept.
        var material = FaceMaterials.Shared(materials, out var lost);
        var vertices = mesh.Vertices.Select(GeometryReader.ToXyz).ToList();

        using var builder = new TessellatedShapeBuilder();
        // "Solid/Abort", "AnyGeometry/Mesh" and "Mesh/Salvage" are the only pairs Revit supports.
        builder.Target = TessellatedShapeBuilderTarget.AnyGeometry;
        builder.Fallback = TessellatedShapeBuilderFallback.Mesh;
        builder.OpenConnectedFaceSet(closed);
        for (var i = 0; i < mesh.Triangles.Count; i += 3)
        {
            var corners = new List<XYZ> { vertices[mesh.Triangles[i]], vertices[mesh.Triangles[i + 1]], vertices[mesh.Triangles[i + 2]] };
            var face = new TessellatedFace(corners, material ?? ElementId.InvalidElementId);
            if (builder.DoesFaceHaveEnoughLoopsAndVertices(face))
                builder.AddFace(face);
            GC.KeepAlive(face);
        }

        builder.CloseConnectedFaceSet();
        builder.Build();
        var objects = Held.Call(builder.GetBuildResult(), r => r.GetGeometricalObjects()).ToList();
        return objects.Count == 0
            ? Failed("TessellatedShapeBuilder built nothing.")
            : new RebuiltShape(reason is null ? RebuildRoute.Exact : RebuildRoute.Mesh, reason, objects, materialsLost: lost);
    }

    private RebuiltShape FromPrimitive(PrimitiveDef primitive)
    {
        if (primitive?.Members is null)
            return Failed("The primitive is null or has no members.");

        var created = _codec.Create(primitive);
        if (created.Value is GeometryObject exact)
            return new RebuiltShape(RebuildRoute.Exact, null, new[] { exact }, unproven: created.Unproven);

        var reason = created.Problem ?? $"{primitive.Type} is not a geometry object.";
        if (!primitive.Members.TryGetValue(GeometryCatalog.TessellationMember, out var points))
            return Failed(reason);

        var polyline = new PrimitiveDef { Type = GeometryCatalog.PolylineType };
        polyline.Members[GeometryCatalog.PolylineMember] = points;
        var approximate = _codec.Create(polyline);
        return approximate.Value is GeometryObject built
            ? new RebuiltShape(RebuildRoute.Mesh, reason, new[] { built })
            : Failed(reason + " " + approximate.Problem);
    }

    /// <summary>The consecutive pairs of points of a polyline, each joined by a curve; null where two are too close.</summary>
    internal IEnumerable<Curve?> Segments(IList<XYZ> points)
    {
        for (var i = 1; i < points.Count; i++)
        {
            var segment = new PrimitiveDef { Type = GeometryCatalog.SegmentType };
            segment.Members[nameof(Curve.GetEndPoint)] = ValueNode.FromMap(new Dictionary<string, ValueNode>(StringComparer.Ordinal)
            {
                ["0"] = _codec.ReadNode(points[i - 1]),
                ["1"] = _codec.ReadNode(points[i])
            });
            yield return _codec.Create(segment).Value as Curve;
        }
    }

    // ---------------------------------------------------------------- shared

    /// <summary>One mesh of several, with equal vertices joined.</summary>
    internal static MeshDef Merge(IEnumerable<MeshDef> meshes)
    {
        var merged = new MeshDef();
        var known = new Dictionary<(double, double, double), int>();
        foreach (var mesh in meshes)
        {
            foreach (var vertex in mesh.Triangles)
            {
                var point = mesh.Vertices[vertex];
                if (!known.TryGetValue((point.X, point.Y, point.Z), out var index))
                {
                    known.Add((point.X, point.Y, point.Z), index = merged.Vertices.Count);
                    merged.Vertices.Add(point);
                }

                merged.Triangles.Add(index);
            }
        }

        return merged;
    }

    private static GeometryObject Place(GeometryObject item, Transform transform)
    {
        GeometryObject placed = item switch
        {
            Solid solid => SolidUtils.CreateTransformed(solid, transform),
            Mesh mesh => mesh.get_Transformed(transform),
            Curve curve => curve.CreateTransformed(transform),
            _ => GeometryCatalog.Points(item) is { } form ? form.Place(item, transform) : throw new NotSupportedException($"A {item.GetType().Name} cannot be placed.")
        };

        // See Held.
        GC.KeepAlive(transform);
        GC.KeepAlive(item);
        return placed;
    }

    private RebuiltShape Attempt(Func<RebuiltShape> build)
    {
        try
        {
            return build();
        }
        catch (Exception exception)
        {
            return Failed(ExceptionText.Describe(exception, _exceptionMessages));
        }
    }

    private static RebuiltShape Failed(string reason) => new(RebuildRoute.Failed, reason, Array.Empty<GeometryObject>());
}
