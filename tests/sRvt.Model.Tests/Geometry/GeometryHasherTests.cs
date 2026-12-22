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
    internal const string EveryKindHash = "645004bea0b8decc9be4204e191c3b44d93a6664a76235fa46c6d3e0e90abff1";
    private const string CubeHash = "de1866d9bd6b04c532e639de80c4732d28c125d0f60765221d71a29f02f608ac";

    /// <summary>Computed by a separate script with exact rational arithmetic, not by this library.</summary>
    private const string NumbersHash = "ad050b633554112c4eeaec019033e020cfd521d500f6208b45cf13972bb8447d";

    /// <summary>As <see cref="NumbersHash"/>.</summary>
    private const string PlacementHash = "102c3b0a9a32af95e3dbd1d4ce5142298c5f449ae6e473dba8113fce0860fd35";

    private static string Shape(params BRepDef[] solids) => GeometryHasher.Shape(new GeometryBlob { Solids = solids.ToList() });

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
            Edges = { new EdgeDef { Curve = Primitive("Spline", ("Knots", V(numbers.ToArray()))) } }
        }).Should().Be(NumbersHash);
    }

    [Fact]
    public void A_change_above_the_rounding_changes_the_hash_and_one_below_it_does_not()
    {
        Shape(Moved(1e-6)).Should().NotBe(Shape(EveryKind()));
        Shape(Moved(1e-12)).Should().Be(Shape(EveryKind()));
        Corner(Moved(1e-12)).AsDouble.Should().NotBe(0.25, "the stored number keeps the difference");

        static BRepDef Moved(double by)
        {
            var brep = EveryKind();
            Corner(brep).AsDouble += by;
            return brep;
        }

        static ValueNode Corner(BRepDef brep) => At(brep.Faces[4].Surface!, "NurbsData", "GetControlPoints", "3", "Z");
    }

    /// <summary>
    /// Numbers take a 64-bit way below about 8.6e9 and <see cref="System.Numerics.BigInteger"/> above it.
    /// Both must give what the plain formula gives, most of all around the edge and at halves of a unit.
    /// </summary>
    [Fact]
    public void Every_number_reads_as_the_exact_formula_gives_it()
    {
        var number = (Func<double, string>)Delegate.CreateDelegate(typeof(Func<double, string>),
            typeof(GeometryHasher).Assembly.GetType("sRvt.GeometryText")!.GetMethod("Number",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!);
        var random = new Random(20261221);
        var values = new List<double> { 0, -0.0, double.Epsilon, -double.Epsilon, double.MaxValue, double.MinValue, 5e-10, -5e-10, 4.9999999999e-10 };
        for (var exponent = 0; exponent < 2047; exponent++)
        {
            foreach (var mantissa in new[] { 0L, 1L, 0xFFFFFFFFFFFFFL, 0x8000000000000L })
            {
                var bits = ((long)exponent << 52) | mantissa;
                values.Add(BitConverter.Int64BitsToDouble(bits));
                values.Add(-BitConverter.Int64BitsToDouble(bits));
            }
        }

        for (var i = 0; i < 200_000; i++)
        {
            var bits = ((long)random.Next(900, 1110) << 52) | ((long)random.Next() << 21 ^ random.Next()) & 0xFFFFFFFFFFFFFL;
            values.Add(random.Next(2) == 0 ? BitConverter.Int64BitsToDouble(bits) : -BitConverter.Int64BitsToDouble(bits));
        }

        // Exact halves of a unit, which round away from zero.
        for (var units = 0L; units < 2000; units++)
            values.Add((units + 0.5) / 1024 / 1_000_000_000 * 1024);

        foreach (var value in values)
            number(value).Should().Be(Formula(value), "for the bits {0:X16}", BitConverter.DoubleToInt64Bits(value));

        static string Formula(double value)
        {
            var bits = BitConverter.DoubleToInt64Bits(value);
            var exponent = (int)((bits >> 52) & 0x7FF);
            var mantissa = bits & 0xFFFFFFFFFFFFFL;
            if (exponent == 2047) return mantissa != 0 ? "NaN" : bits < 0 ? "-Infinity" : "Infinity";
            if (exponent == 0) exponent = 1;
            else mantissa |= 1L << 52;
            var shift = exponent - 1075;
            var units = mantissa * new System.Numerics.BigInteger(1_000_000_000);
            units = shift >= 0 ? units << shift : (units + (System.Numerics.BigInteger.One << (-shift - 1))) >> -shift;
            return (bits < 0 ? -units : units).ToString(System.Globalization.CultureInfo.InvariantCulture);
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

        GeometryHasher.Shape(new GeometryBlob
            {
                Solids = { cube, hole }, Meshes = { Triangle(), other }, Primitives = { Line(P(0, 0, 0), P(1, 0, 0)), Line(P(0, 0, 0), P(2, 0, 0)) }
            })
            .Should().Be(GeometryHasher.Shape(new GeometryBlob
            {
                Solids = { hole, cube }, Meshes = { other, Triangle() }, Primitives = { Line(P(0, 0, 0), P(2, 0, 0)), Line(P(0, 0, 0), P(1, 0, 0)) }
            }));
        Shape(cube, cube).Should().NotBe(Shape(cube), "a second solid counts even when it is the same");
    }

    [Fact]
    public void Only_the_shape_is_hashed()
    {
        var blob = new GeometryBlob { Solids = { Cube() } };
        blob.Summary = new GeometrySummary { Volume = 8 };
        blob.Sat = new SatBlob { Format = "acis-sat" };
        blob.Solids[0].Fallback = Triangle();
        blob.Solids[0].BuildOrder = new List<int> { 5, 4, 3, 2, 1, 0 };
        blob.Solids[0].IsVoid = true;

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
            ["co-edge edge"] = b => b.Faces[0].Loops[0].CoEdges[0].EdgeId = 3,
            ["face mesh"] = b => b.Faces.Single(f => f.Mesh is not null).Mesh!.Vertices[0].Z = 0.75,
            ["unused edge"] = b => b.Edges.Add(new EdgeDef { Id = 99, Curve = Line(P(0, 0, 0), P(3, 0, 0)) }),
            ["type"] = b => b.Faces[0].Surface!.Type = "Autodesk.Revit.DB.Surface",
            ["member"] = b => b.Faces[0].Surface!.Members.Remove("XVec"),
            ["member name"] = b =>
            {
                b.Faces[0].Surface!.Members.Add("U", b.Faces[0].Surface!.Members["XVec"]);
                b.Faces[0].Surface!.Members.Remove("XVec");
            }
        };

        foreach (var change in changes)
        {
            var brep = EveryKind();
            change.Value(brep);
            Shape(brep).Should().NotBe(EveryKindHash, change.Key);
        }

        GeometryHasher.Shape(new GeometryBlob { Solids = { EveryKind() }, Meshes = { Triangle() } }).Should().NotBe(EveryKindHash, "meshes");
        GeometryHasher.Shape(new GeometryBlob { Solids = { EveryKind() }, Primitives = { Line(P(0, 0, 0), P(1, 0, 0)) } })
            .Should().NotBe(EveryKindHash, "primitives");
    }

    /// <summary>Two values that are not the same value never read the same.</summary>
    [Fact]
    public void Values_of_different_kinds_hash_differently()
    {
        var values = new[]
        {
            V(1), ValueNode.FromInteger(1), ValueNode.FromInteger(1000000000), ValueNode.FromBool(true), ValueNode.FromBool(false),
            ValueNode.Null(), ValueNode.FromString("1"), ValueNode.FromString("1\",\"b\":\"1"), ValueNode.FromString("n"),
            ValueNode.FromEnum("Autodesk.Revit.DB.Anything", "1"), ValueNode.FromTypeId("1"), ValueNode.FromRef("1"), ValueNode.FromGeometry("1"),
            ValueNode.Error("1"), ValueNode.Denied("1"), ValueNode.Truncated("1"), ValueNode.Truncated("1", 5),
            V(1, 2), V(2, 1), ValueNode.FromList([V(1), V(2)], ordered: false), ValueNode.FromList([V(1, 2)], ordered: true),
            V(new double[0]), ValueNode.FromMap([]), ValueNode.FromObject("1", []), ValueNode.FromObject("2", []),
            ValueNode.FromMap(new Dictionary<string, ValueNode> { ["a"] = V(1) }),
            ValueNode.FromObject("1", new Dictionary<string, ValueNode> { ["a"] = V(1) })
        };

        values.Select(v => GeometryHasher.Shape(new GeometryBlob { Primitives = { Primitive("T", ("a", v)) } }))
            .Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void The_order_members_were_read_in_does_not_matter()
    {
        var curve = EveryKind().Edges[1].Curve!;
        var reversed = new PrimitiveDef
        {
            Type = curve.Type, Members = curve.Members.Reverse().ToDictionary(m => m.Key, m => m.Value)
        };

        GeometryHasher.Shape(new GeometryBlob { Primitives = { reversed } })
            .Should().Be(GeometryHasher.Shape(new GeometryBlob { Primitives = { curve } }));
    }

    /// <summary>The validator recomputes hashes from JSON, perhaps on the other runtime.</summary>
    [Fact]
    public void Hashes_survive_json()
    {
        var blob = new GeometryBlob { Solids = { EveryKind(), CubeWithHole() }, Meshes = { Triangle() }, Primitives = { Line(P(0, 0, 0), P(1, 0, 0)) } };
        var random = new Random(5);
        blob.Solids[0].Edges[2].Curve!.Members["Knots"] = V(Enumerable.Range(0, 2000).Select(_ => (random.NextDouble() - 0.5) * 1e4)
            .Concat([double.NaN, double.PositiveInfinity, double.NegativeInfinity]).ToArray());

        var json = CanonicalJson.Serialize(blob);
        var restored = CanonicalJson.Deserialize<GeometryBlob>(json);

        CanonicalJson.Serialize(restored).Should().Be(json);
        GeometryHasher.Shape(restored).Should().Be(GeometryHasher.Shape(blob));
        GeometryHasher.Placement(CanonicalJson.Deserialize<TransformDef>(CanonicalJson.Serialize(Placement())))
            .Should().Be(PlacementHash);
    }
}
