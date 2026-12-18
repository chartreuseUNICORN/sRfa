using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt.Model.Tests;

/// <summary>
/// Hand-built B-reps for the geometry tests. Compiled into sRvt.Reflection.Tests as well, so that
/// the hashes are checked on net48 and net8.0; keep it free of anything only one of them has.
/// </summary>
internal static class GeometrySamples
{
    internal static PointDef P(double x, double y, double z) => new PointDef { X = x, Y = y, Z = z };

    /// <summary>A primitive of any type. The type names here are only data; nothing in the model knows them.</summary>
    internal static PrimitiveDef Primitive(string type, params (string Name, ValueNode Value)[] members) =>
        new PrimitiveDef { Type = type, Members = members.ToDictionary(m => m.Name, m => m.Value) };

    internal static ValueNode V(double value) => ValueNode.FromDouble(value);

    internal static ValueNode V(PointDef p) => ValueNode.FromObject(
        "Autodesk.Revit.DB.XYZ",
        new Dictionary<string, ValueNode> { ["X"] = V(p.X), ["Y"] = V(p.Y), ["Z"] = V(p.Z) });

    internal static ValueNode V(params double[] values) => ValueNode.FromList(values.Select(V).ToList(), ordered: true);

    internal static ValueNode V(params PointDef[] points) => ValueNode.FromList(points.Select(V).ToList(), ordered: true);

    internal static ValueNode V(PrimitiveDef primitive) => ValueNode.FromObject(primitive.Type!, primitive.Members);

    /// <summary>What a member that takes an index reads as.</summary>
    internal static ValueNode Indexed(params ValueNode[] values) => ValueNode.FromMap(
        Enumerable.Range(0, values.Length).ToDictionary(i => i.ToString(), i => values[i]));

    internal static PrimitiveDef Line(PointDef start, PointDef end) =>
        Primitive("Autodesk.Revit.DB.Line", ("GetEndPoint", Indexed(V(start), V(end))));

    /// <summary>The value at a path of member names, map keys and list positions.</summary>
    internal static ValueNode At(PrimitiveDef primitive, params string[] path) =>
        path.Skip(1).Aggregate(primitive.Members[path[0]], (value, step) =>
            value.Items is { } items ? items[int.Parse(step)] : (value.Members ?? value.Entries)![step]);

    internal static CoEdgeDef Use(int edge, bool reversed = false) => new CoEdgeDef { EdgeId = edge, Reversed = reversed };

    internal static LoopDef Loop(params CoEdgeDef[] coEdges) => new LoopDef { CoEdges = coEdges.ToList() };

    internal static FaceDef Face(PrimitiveDef surface, params LoopDef[] loops) =>
        new FaceDef { Surface = surface, OrientationMatchesSurface = true, Loops = loops.ToList() };

    /// <summary>A unit-frame plane through <paramref name="origin"/> with the given axes.</summary>
    internal static PrimitiveDef Plane(PointDef origin, PointDef x, PointDef y, PointDef z) => Primitive(
        "Autodesk.Revit.DB.Plane", ("Origin", V(origin)), ("XVec", V(x)), ("YVec", V(y)), ("Normal", V(z)));

    /// <summary>A cube of side 2 at the origin: six congruent faces.</summary>
    internal static BRepDef Cube(double side = 2) => Box(side, false);

    /// <summary>A cube whose top and bottom have a square hole through them, so two faces have two loops.</summary>
    internal static BRepDef CubeWithHole() => Box(2, true);

    private static BRepDef Box(double side, bool hole)
    {
        double s = side, a = side / 4, b = side * 3 / 4;
        var vertices = new[]
        {
            P(0, 0, 0), P(s, 0, 0), P(s, s, 0), P(0, s, 0), P(0, 0, s), P(s, 0, s), P(s, s, s), P(0, s, s),
            P(a, a, 0), P(b, a, 0), P(b, b, 0), P(a, b, 0), P(a, a, s), P(b, a, s), P(b, b, s), P(a, b, s)
        };

        PointDef px = P(1, 0, 0), nx = P(-1, 0, 0), py = P(0, 1, 0), ny = P(0, -1, 0), pz = P(0, 0, 1), nz = P(0, 0, -1);
        var faces = new List<(PrimitiveDef Surface, int[][] Loops)>
        {
            (Plane(vertices[0], py, px, nz), hole ? [[0, 3, 2, 1], [8, 9, 10, 11]] : [[0, 3, 2, 1]]),
            (Plane(vertices[4], px, py, pz), hole ? [[4, 5, 6, 7], [12, 15, 14, 13]] : [[4, 5, 6, 7]]),
            (Plane(vertices[0], px, pz, ny), [[0, 1, 5, 4]]),
            (Plane(vertices[1], py, pz, px), [[1, 2, 6, 5]]),
            (Plane(vertices[2], nx, pz, py), [[2, 3, 7, 6]]),
            (Plane(vertices[3], ny, pz, nx), [[3, 0, 4, 7]])
        };
        if (hole)
        {
            faces.Add((Plane(vertices[8], px, pz, py), [[8, 12, 13, 9]]));
            faces.Add((Plane(vertices[9], py, pz, nx), [[9, 13, 14, 10]]));
            faces.Add((Plane(vertices[10], nx, pz, ny), [[10, 14, 15, 11]]));
            faces.Add((Plane(vertices[11], ny, pz, px), [[11, 15, 12, 8]]));
        }

        var brep = new BRepDef { Kind = BRepKinds.Solid };
        var edges = new Dictionary<(int, int), int>();
        foreach (var (surface, loops) in faces)
        {
            var face = Face(surface);
            foreach (var corners in loops)
            {
                var loop = new LoopDef();
                for (var i = 0; i < corners.Length; i++)
                {
                    int from = corners[i], to = corners[(i + 1) % corners.Length];
                    if (edges.TryGetValue((to, from), out var shared))
                    {
                        loop.CoEdges.Add(Use(shared, reversed: true));
                        continue;
                    }

                    edges.Add((from, to), brep.Edges.Count);
                    loop.CoEdges.Add(Use(brep.Edges.Count));
                    brep.Edges.Add(new EdgeDef { Id = brep.Edges.Count, Curve = Line(vertices[from], vertices[to]) });
                }

                face.Loops.Add(loop);
            }

            brep.Faces.Add(face);
        }

        return brep;
    }

    /// <summary>Both B-reps as one, sharing nothing.</summary>
    internal static BRepDef Union(params BRepDef[] parts)
    {
        var result = new BRepDef { Kind = parts[0].Kind };
        foreach (var part in parts)
        {
            var offset = result.Edges.Count;
            result.Edges.AddRange(part.Edges.Select(e => new EdgeDef { Id = e.Id + offset, Curve = e.Curve }));
            result.Faces.AddRange(part.Faces.Select(f => new FaceDef
            {
                Surface = f.Surface,
                OrientationMatchesSurface = f.OrientationMatchesSurface,
                Loops = f.Loops.Select(l => Loop(l.CoEdges.Select(c => Use(c.EdgeId + offset, c.Reversed)).ToArray())).ToList()
            }));
        }

        return result;
    }

    /// <summary>
    /// <paramref name="count"/> identical faces in a closed chain: every edge has the same curve, and
    /// each face shares one edge with the face before it and one with the face after it. Nothing
    /// but that sharing tells one face from another.
    /// </summary>
    internal static BRepDef Ring(int count)
    {
        var brep = new BRepDef { Kind = BRepKinds.OpenShell };
        for (var i = 0; i < count; i++)
        {
            brep.Edges.Add(new EdgeDef { Id = i, Curve = Line(P(0, 0, 0), P(1, 0, 0)) });
            brep.Faces.Add(Face(
                Plane(P(0, 0, 0), P(1, 0, 0), P(0, 1, 0), P(0, 0, 1)),
                Loop(Use(i), Use((i + 1) % count, reversed: true))));
        }

        return brep;
    }

    /// <summary>
    /// Curves and surfaces that between them hold every kind of value a capture can, a type that does
    /// not exist, and a face with no surface. Not a real shape.
    /// </summary>
    internal static BRepDef EveryKind()
    {
        var brep = new BRepDef { Kind = BRepKinds.OpenShell };
        foreach (var curve in Curves())
            brep.Edges.Add(new EdgeDef { Id = brep.Edges.Count, Curve = curve });

        foreach (var surface in Surfaces())
        {
            brep.Faces.Add(new FaceDef
            {
                Surface = surface,
                Mesh = surface is null ? Triangle() : null,
                OrientationMatchesSurface = brep.Faces.Count % 2 == 0,
                Loops = { Loop(Use(brep.Faces.Count % brep.Edges.Count, brep.Faces.Count % 2 == 1)) }
            });
        }

        return brep;
    }

    internal static MeshDef Triangle() => new MeshDef
    {
        Vertices = { P(0, 0, 0.5), P(1.25, 0, 0.5), P(0, 1.75, 0.5) },
        Triangles = { 0, 1, 2 }
    };

    private static IEnumerable<PrimitiveDef> Curves()
    {
        yield return Line(P(0, 0, 0), P(1.5, 0, 0));
        yield return Primitive("Autodesk.Revit.DB.Arc",
            ("Center", V(P(1, 2, 3))), ("XDirection", V(P(1, 0, 0))), ("YDirection", V(P(0, 1, 0))), ("Radius", V(0.1)),
            ("GetEndParameter", Indexed(V(0.25), V(1.5))), ("IsBound", ValueNode.FromBool(true)));
        yield return Primitive("Autodesk.Revit.DB.NurbSpline",
            ("Degree", ValueNode.FromInteger(2)), ("CtrlPoints", V(P(0, 0, 0), P(1, 1.125, 0), P(2, 0, 0))),
            ("Knots", V(0, 0, 0, 1, 1, 1)), ("Weights", V(1, 0.5, 1)), ("isRational", ValueNode.FromBool(true)));
        yield return Primitive("Another.Product.Clothoid",
            ("Name", ValueNode.FromString("a \"quoted\" \\ name\nin two lines")), ("Tag", ValueNode.FromEnum("Autodesk.Revit.DB.HorizontalAlign", "Left")),
            ("Unit", ValueNode.FromTypeId("autodesk.unit.unit:feet-1.0.1")), ("Parent", ValueNode.Null()),
            ("Style", ValueNode.FromRef(BuiltInRefs.Category("OST_Lines"))), ("Curvature", V(double.PositiveInfinity)),
            ("Stations", ValueNode.FromList(new List<ValueNode> { V(1), V(2) }, ordered: false)));
        yield return Primitive("Another.Product.Broken",
            ("Threw", ValueNode.Error("System.InvalidOperationException")), ("Denied", ValueNode.Denied(ValueReasons.Determinism)),
            ("Cut", ValueNode.Truncated(ValueReasons.MaxCollectionSize, 5000)), ("Cyclic", ValueNode.Truncated(ValueReasons.Cycle)));
    }

    private static IEnumerable<PrimitiveDef?> Surfaces()
    {
        yield return Plane(P(1, 2, 3), P(1, 0, 0), P(0, 1, 0), P(0, 0, 1));
        yield return Primitive("Autodesk.Revit.DB.CylindricalSurface",
            ("Origin", V(P(1, 2, 3))), ("Axis", V(P(0, 0, 1))), ("Radius", V(0.25)));
        yield return Primitive("Autodesk.Revit.DB.RevolvedSurface",
            ("Origin", V(P(1, 2, 3))), ("Axis", V(P(0, 0, 1))), ("GetProfileCurve", V(Line(P(1, 0, 0), P(2, 0, 3)))));
        yield return Primitive("Autodesk.Revit.DB.RuledSurface",
            ("HasFirstProfilePoint", ValueNode.FromBool(true)), ("GetFirstProfilePoint", V(P(0, 0, 7))),
            ("GetSecondProfileCurve", V(Line(P(0, 1, 0), P(1, 1, 1)))));
        yield return Primitive("Autodesk.Revit.DB.HermiteSurface",
            ("NurbsData", ValueNode.FromObject("Autodesk.Revit.DB.NurbsSurfaceData", new Dictionary<string, ValueNode>
            {
                ["DegreeU"] = ValueNode.FromInteger(1), ["GetKnotsU"] = V(0, 0, 1, 1),
                ["GetControlPoints"] = V(P(0, 0, 0), P(0, 1, 0), P(1, 0, 0), P(1, 1, 0.25))
            })));
        yield return null;
    }

    /// <summary>The same shape the way another read of Revit could give it: edges, faces, loops and loop starts in another order.</summary>
    internal static BRepDef Shuffle(BRepDef brep, Random random)
    {
        var edges = Shuffled(brep.Edges, random);
        var ids = new Dictionary<int, int>();
        foreach (var edge in edges)
            ids.Add(edge.Id, 100 + ids.Count * 3);

        return new BRepDef
        {
            Kind = brep.Kind,
            Edges = edges.Select(e => new EdgeDef { Id = ids[e.Id], Curve = e.Curve }).ToList(),
            Faces = Shuffled(brep.Faces, random).Select(f => new FaceDef
            {
                Surface = f.Surface,
                OrientationMatchesSurface = f.OrientationMatchesSurface,
                Mesh = f.Mesh,
                Loops = Shuffled(f.Loops, random).Select(l =>
                {
                    var start = l.CoEdges.Count == 0 ? 0 : random.Next(l.CoEdges.Count);
                    return Loop(l.CoEdges.Skip(start).Concat(l.CoEdges.Take(start))
                        .Select(c => Use(ids[c.EdgeId], c.Reversed)).ToArray());
                }).ToList()
            }).ToList(),
            Fallback = brep.Fallback
        };
    }

    internal static List<T> Shuffled<T>(IEnumerable<T> items, Random random)
    {
        var list = items.ToList();
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }
}
