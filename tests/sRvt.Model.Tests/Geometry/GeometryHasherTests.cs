using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Serialization;
using static sRvt.Model.Tests.GeometrySamples;

namespace sRvt.Model.Tests;

/// <summary>
/// docs/GEOMETRY-PLAN.md, "Hashes". The golden literals run on net8.0 here and on net48 through
/// sRvt.Reflection.Tests; a literal that has to change means every hash ever written changes.
/// </summary>
public class GeometryHasherTests
{
    internal const string EveryKindHash = "32c17b79759ed663842b3d2f5ff51cdfd4af1e36d96435a81c9f0f42083f22b7";
    private const string CubeHash = "0b1362f1dff46c74c0e028613d56d77c6d423b5ba9e8c0fa6c88b8a6410695a3";

    /// <summary>Computed by a separate script with exact rational arithmetic, not by this library.</summary>
    private const string NumbersHash = "19af0f2e648317a99efc49ac9c82308b8443bded4143a5ba389d0412077bb622";

    /// <summary>As <see cref="NumbersHash"/>.</summary>
    private const string PlacementHash = "102c3b0a9a32af95e3dbd1d4ce5142298c5f449ae6e473dba8113fce0860fd35";

    private static string Shape(params BRepDef[] solids) => GeometryHasher.Shape(solids, []);

    private static TransformDef Placement() => new TransformDef
    {
        Origin = P(10.1, -20.000000000499999, 0.0000000005), BasisX = P(0, 1, 0), BasisY = P(-1, 0, 0), BasisZ = P(0, 0, 1),
        Scale = 1
    };

    [Fact]
    public void The_hashes_are_the_same_on_every_runtime()
    {
        Shape(EveryKind()).Should().Be(EveryKindHash);
        Shape(Cube()).Should().Be(CubeHash);
        GeometryHasher.Placement(Placement()).Should().Be(PlacementHash);
    }

    /// <summary>5000 doubles from raw bits: every magnitude, subnormals, both signs, infinities and NaN.</summary>
    [Fact]
    public void Numbers_of_every_magnitude_hash_the_same_on_every_runtime()
    {
        var numbers = new List<double> { 0, -0.0, 5e-324, double.MaxValue, double.NaN, double.PositiveInfinity, double.NegativeInfinity };
        var state = 88172645463325252UL;
        for (var i = 0; i < 5000; i++)
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            numbers.Add(BitConverter.Int64BitsToDouble((long)state));

            // And the range a model uses, which uniform bits rarely hit.
            numbers.Add((long)state / 1e15);
        }

        Shape(new BRepDef
        {
            Kind = BRepKinds.Solid,
            Edges = { new EdgeDef { Curve = new CurveDef { Kind = CurveKinds.NurbSpline, Knots = numbers } } }
        }).Should().Be(NumbersHash);
    }

    [Fact]
    public void A_change_above_the_rounding_changes_the_hash_and_one_below_it_does_not()
    {
        Shape(Moved(1e-6)).Should().NotBe(Shape(EveryKind()));
        Shape(Moved(1e-12)).Should().Be(Shape(EveryKind()));
        Moved(1e-12).Faces.Single(f => f.Surface!.Kind == SurfaceKinds.Nurbs).Surface!.ControlPoints![3].Z
            .Should().NotBe(0.25, "the stored number keeps the difference");

        static BRepDef Moved(double by)
        {
            var brep = EveryKind();
            brep.Faces.Single(f => f.Surface!.Kind == SurfaceKinds.Nurbs).Surface!.ControlPoints![3].Z += by;
            return brep;
        }
    }

    [Fact]
    public void Negative_zero_is_zero()
    {
        foreach (var zero in new[] { -0.0, -1e-10 })
        {
            var placement = Placement();
            placement.BasisX!.X = zero;
            GeometryHasher.Placement(placement).Should().Be(PlacementHash);
        }
    }

    [Fact]
    public void Solids_and_meshes_hash_in_any_order()
    {
        var cube = Cube();
        var hole = CubeWithHole();
        var other = new MeshDef { Vertices = { P(0, 0, 0), P(1, 0, 0), P(0, 1, 0) }, Triangles = { 0, 2, 1 } };

        GeometryHasher.Shape([cube, hole], [Triangle(), other])
            .Should().Be(GeometryHasher.Shape([hole, cube], [other, Triangle()]));
        Shape(cube, cube).Should().NotBe(Shape(cube), "a second solid counts even when it is the same");
    }

    [Fact]
    public void Only_the_shape_is_hashed()
    {
        var blob = new GeometryBlob { Solids = { Cube() } };
        blob.Summary = new GeometrySummary { Volume = 8 };
        blob.Sat = new SatBlob { Format = "acis-sat" };
        blob.Solids[0].Fallback = Triangle();
        blob.Solids[0].Faces[0].Material = "BuiltInCategory.OST_Walls";

        GeometryHasher.Shape(blob).Should().Be(CubeHash);
    }

    [Fact]
    public void Everything_else_is_hashed()
    {
        var changes = new Dictionary<string, Action<BRepDef>>
        {
            ["kind"] = b => b.Kind = BRepKinds.Solid,
            ["orientation"] = b => b.Faces[0].OrientationMatchesSurface ^= true,
            ["co-edge direction"] = b => b.Faces[0].Loops[0].CoEdges[0].Reversed ^= true,
            ["co-edge edge"] = b => b.Faces[0].Loops[0].CoEdges[0].EdgeId = 5,
            ["face mesh"] = b => b.Faces.Single(f => f.Mesh is not null).Mesh!.Vertices[0].Z = 0.75,
            ["unused edge"] = b => b.Edges.Add(new EdgeDef { Id = 99, Curve = Line(P(0, 0, 0), P(3, 0, 0)) }),
            ["envelope"] = b => b.Faces[0].Surface!.Envelope!.MaxV = 5
        };

        foreach (var change in changes)
        {
            var brep = EveryKind();
            change.Value(brep);
            Shape(brep).Should().NotBe(EveryKindHash, change.Key);
        }

        GeometryHasher.Shape([EveryKind()], [Triangle()]).Should().NotBe(EveryKindHash, "meshes");
    }

    /// <summary>The validator recomputes hashes from JSON, perhaps on the other runtime.</summary>
    [Fact]
    public void Hashes_survive_json()
    {
        var blob = new GeometryBlob { Solids = { EveryKind(), CubeWithHole() }, Meshes = { Triangle() } };
        var random = new Random(5);
        blob.Solids[0].Edges[3].Curve!.Knots = Enumerable.Range(0, 2000).Select(_ => (random.NextDouble() - 0.5) * 1e4)
            .Concat([double.NaN, double.PositiveInfinity, double.NegativeInfinity]).ToList();
        blob.Solids[0].Edges[1].Curve!.Radius = double.PositiveInfinity;

        var json = CanonicalJson.Serialize(blob);
        var restored = CanonicalJson.Deserialize<GeometryBlob>(json);

        CanonicalJson.Serialize(restored).Should().Be(json);
        GeometryHasher.Shape(restored).Should().Be(GeometryHasher.Shape(blob));
        GeometryHasher.Placement(CanonicalJson.Deserialize<TransformDef>(CanonicalJson.Serialize(Placement())))
            .Should().Be(PlacementHash);
    }
}
