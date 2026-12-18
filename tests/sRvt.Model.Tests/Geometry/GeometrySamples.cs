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

    internal static CurveDef Line(PointDef start, PointDef end) =>
        new CurveDef { Kind = CurveKinds.Line, Points = new List<PointDef> { start, end } };

    internal static CoEdgeDef Use(int edge, bool reversed = false) => new CoEdgeDef { EdgeId = edge, Reversed = reversed };

    internal static LoopDef Loop(params CoEdgeDef[] coEdges) => new LoopDef { CoEdges = coEdges.ToList() };

    internal static FaceDef Face(SurfaceDef surface, params LoopDef[] loops) =>
        new FaceDef { Surface = surface, OrientationMatchesSurface = true, Loops = loops.ToList() };

    /// <summary>A unit-frame plane through <paramref name="origin"/> with the given axes.</summary>
    internal static SurfaceDef Plane(PointDef origin, PointDef x, PointDef y, PointDef z) =>
        new SurfaceDef { Kind = SurfaceKinds.Plane, Origin = origin, BasisX = x, BasisY = y, BasisZ = z };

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
        var faces = new List<(SurfaceDef Surface, int[][] Loops)>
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

    /// <summary>One edge per curve kind and one face per surface kind, every slot used by at least one. Not a real shape.</summary>
    internal static BRepDef EveryKind()
    {
        var brep = new BRepDef { Kind = BRepKinds.OpenShell };
        foreach (var curve in Curves())
            brep.Edges.Add(new EdgeDef { Id = brep.Edges.Count, Curve = curve });

        foreach (var surface in Surfaces())
        {
            var face = Face(surface, Loop(Use(brep.Faces.Count % brep.Edges.Count, brep.Faces.Count % 2 == 1)));
            face.OrientationMatchesSurface = brep.Faces.Count % 2 == 0;
            if (surface.Kind == SurfaceKinds.Unsupported)
                face.Mesh = Triangle();
            brep.Faces.Add(face);
        }

        return brep;
    }

    internal static MeshDef Triangle() => new MeshDef
    {
        Vertices = { P(0, 0, 0.5), P(1.25, 0, 0.5), P(0, 1.75, 0.5) },
        Triangles = { 0, 1, 2 }
    };

    private static IEnumerable<CurveDef> Curves()
    {
        yield return Line(P(0, 0, 0), P(1.5, 0, 0));
        yield return new CurveDef
        {
            Kind = CurveKinds.Arc, Origin = P(1, 2, 3), BasisX = P(1, 0, 0), BasisY = P(0, 1, 0),
            Radius = 0.1, StartParameter = 0.25, EndParameter = 1.5
        };
        yield return new CurveDef
        {
            Kind = CurveKinds.Ellipse, Origin = P(1, 2, 4), BasisX = P(0, 1, 0), BasisY = P(0, 0, 1),
            Radius = 0.75, RadiusY = 0.5, StartParameter = 0, EndParameter = 2
        };
        yield return new CurveDef
        {
            Kind = CurveKinds.NurbSpline, Degree = 2,
            Points = [P(0, 0, 0), P(1, 1.125, 0), P(2, 0, 0)],
            Knots = [0, 0, 0, 1, 1, 1], Weights = [1, 0.5, 1]
        };
        yield return new CurveDef
        {
            Kind = CurveKinds.HermiteSpline, Periodic = false,
            Points = [P(0, 0, 1), P(1, 0.5, 1), P(2, 0, 1)],
            Tangents = [P(1, 1, 0), P(1, 0, 0), P(1, -1, 0)],
            Parameters = [0, 1.25, 2.5]
        };
        yield return new CurveDef
        {
            Kind = CurveKinds.CylindricalHelix, Origin = P(5, 5, 0), BasisX = P(1, 0, 0), BasisZ = P(0, 0, 1),
            Radius = 2, Pitch = -0.5, StartParameter = 0, EndParameter = 12.5
        };
        yield return new CurveDef
        {
            Kind = CurveKinds.Unsupported, Points = [P(9, 0, 0), P(9, 1, 0.5), P(9, 2, 0)]
        };
    }

    private static IEnumerable<SurfaceDef> Surfaces()
    {
        yield return Framed(SurfaceKinds.Plane, s =>
            s.Envelope = new UvBoundsDef { MinU = -1, MinV = -2, MaxU = 3, MaxV = 4 });
        yield return Framed(SurfaceKinds.Cylindrical, s => s.Radius = 0.25);
        yield return Framed(SurfaceKinds.Conical, s => s.HalfAngle = 0.375);
        yield return Framed(SurfaceKinds.Revolved, s => s.Profile = Line(P(1, 0, 0), P(2, 0, 3)));
        yield return new SurfaceDef
        {
            Kind = SurfaceKinds.Ruled, Rail1 = Line(P(0, 0, 0), P(1, 0, 0)), Rail2 = Line(P(0, 1, 0), P(1, 1, 1))
        };
        yield return new SurfaceDef
        {
            Kind = SurfaceKinds.Ruled, RailPoint1 = P(0, 0, 7), Rail2 = Line(P(0, 1, 0), P(1, 1, 1))
        };
        yield return new SurfaceDef
        {
            Kind = SurfaceKinds.Ruled, Rail1 = Line(P(0, 0, 0), P(1, 0, 0)), RailPoint2 = P(0, 0, 8)
        };
        yield return new SurfaceDef
        {
            Kind = SurfaceKinds.Hermite, CountU = 2, CountV = 2, PeriodicU = false, PeriodicV = false,
            Points = [P(0, 0, 0), P(0, 1, 0), P(1, 0, 0), P(1, 1, 0.5)],
            ParametersU = [0, 1], ParametersV = [0, 1.5],
            TangentsU = [P(1, 0, 0), P(1, 0, 0), P(1, 0, 0), P(1, 0, 0.5)],
            TangentsV = [P(0, 1, 0), P(0, 1, 0), P(0, 1, 0.5), P(0, 1, 0.5)],
            MixedDerivatives = [P(0, 0, 0), P(0, 0, 0), P(0, 0, 0), P(0, 0, 0.5)]
        };
        yield return new SurfaceDef
        {
            Kind = SurfaceKinds.Nurbs, DegreeU = 1, DegreeV = 1, KnotsU = [0, 0, 1, 1], KnotsV = [0, 0, 2, 2],
            ControlPoints = [P(0, 0, 0), P(0, 1, 0), P(1, 0, 0), P(1, 1, 0.25)], Weights = [1, 1, 1, 0.5],
            ReverseOrientation = true
        };
        yield return new SurfaceDef { Kind = SurfaceKinds.Unsupported };
    }

    private static SurfaceDef Framed(string kind, Action<SurfaceDef> set)
    {
        var surface = Plane(P(1, 2, 3), P(1, 0, 0), P(0, 1, 0), P(0, 0, 1));
        surface.Kind = kind;
        set(surface);
        return surface;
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
                Material = f.Material,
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
