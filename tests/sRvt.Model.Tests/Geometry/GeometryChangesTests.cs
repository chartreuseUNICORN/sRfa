using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Serialization;
using static sRvt.Model.Tests.GeometrySamples;

namespace sRvt.Model.Tests;

/// <summary>The table in docs/GEOMETRY-PLAN.md, "Hashes".</summary>
public class GeometryChangesTests
{
    private static NodeGeometry Node(params string[] shapes) => new NodeGeometry
    {
        Shapes = shapes.Select(s => new PlacedShape { Shape = s.Substring(0, 1), PlacementHash = s.Substring(1) }).ToList()
    };

    /// <summary>Each shape is one letter for its hash and one for its placement's.</summary>
    [Theory]
    [InlineData("sp", "sp", GeometryChange.Unchanged)]
    [InlineData("sp", "sq", GeometryChange.Moved)]
    [InlineData("sp", "tp", GeometryChange.ShapeChanged)]
    [InlineData("sp", "tq", GeometryChange.ShapeChangedAndMoved)]
    [InlineData("sp tq", "tq sp", GeometryChange.Unchanged)]
    [InlineData("sp sq", "sq sr", GeometryChange.Moved)]
    [InlineData("sp tq", "sq tp", GeometryChange.Moved)]
    [InlineData("sp tq", "sp uq", GeometryChange.ShapeChanged)]
    [InlineData("sp tq", "sr uq", GeometryChange.ShapeChangedAndMoved)]
    [InlineData("sp", "sp tq", GeometryChange.ShapeChanged)]
    [InlineData("sp", "", GeometryChange.ShapeChanged)]
    public void Classifies_by_shape_and_placement(string a, string b, GeometryChange expected)
    {
        var before = Node(a.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        var after = Node(b.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        after.Box = new BoxDef();

        GeometryChanges.Classify(before, after).Should().Be(expected);
        GeometryChanges.Classify(after, before).Should().Be(expected);
    }

    [Fact]
    public void A_node_without_geometry_is_the_callers_case()
    {
        var act = () => GeometryChanges.Classify(new NodeGeometry(), null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>Every number moved by up to <paramref name="by"/>, which puts many on the other side of a rounding boundary.</summary>
    private static GeometryBlob Noisy(GeometryBlob blob, double by, Random random)
    {
        var noisy = CanonicalJson.Deserialize<GeometryBlob>(CanonicalJson.Serialize(blob));
        foreach (var brep in noisy.Solids)
        {
            foreach (var primitive in brep.Edges.Select(e => e.Curve!).Concat(brep.Faces.Where(f => f.Surface is not null).Select(f => f.Surface!)))
                Shift(primitive.Members.Values);
        }

        noisy.Solids = Shuffled(noisy.Solids.Select(s => Shuffle(s, random)), random);
        return noisy;

        void Shift(IEnumerable<ValueNode> values)
        {
            foreach (var value in values)
            {
                if (value.AsDouble is not null)
                    value.AsDouble += (random.NextDouble() * 2 - 1) * by;
                Shift((value.Items ?? Enumerable.Empty<ValueNode>())
                    .Concat(value.Members?.Values ?? Enumerable.Empty<ValueNode>())
                    .Concat(value.Entries?.Values ?? Enumerable.Empty<ValueNode>()));
            }
        }
    }

    private static GeometryBlob Blob() => new GeometryBlob
    {
        Solids = { Cube(), CubeWithHole(), EveryKind(), Cube(2.5) }, Meshes = { Triangle() }, Primitives = { Line(P(0, 0, 0), P(1, 0, 0)) }
    };

    [Fact]
    public void Noise_is_not_a_shape_change_once_the_numbers_are_compared()
    {
        var random = new Random(6);
        for (var i = 0; i < 100; i++)
        {
            GeometryBlob before = Blob(), after = Noisy(before, 4e-9, random);
            GeometryHasher.Shape(after).Should().NotBe(GeometryHasher.Shape(before), "the hash alone sees the noise");

            var shapesBefore = new Dictionary<string, GeometryBlob> { ["s"] = before };
            var shapesAfter = new Dictionary<string, GeometryBlob> { ["t"] = after };
            GeometryChanges.Classify(Node("sp"), Node("tp")).Should().Be(GeometryChange.ShapeChanged);
            GeometryChanges.Classify(Node("sp"), Node("tp"), shapesBefore, shapesAfter).Should().Be(GeometryChange.Unchanged);
            GeometryChanges.Classify(Node("sp"), Node("tq"), shapesBefore, shapesAfter).Should().Be(GeometryChange.Moved);
        }
    }

    [Fact]
    public void A_real_difference_is_a_shape_change()
    {
        var changes = new Dictionary<string, Action<GeometryBlob>>
        {
            ["a number just over the tolerance"] = b => At(b.Primitives[0], "GetEndPoint", "1", "X").AsDouble += 1.1e-7,
            ["a mesh vertex"] = b => b.Meshes[0].Vertices[0].X += 1e-6,
            ["a number that is not a double"] = b => b.Solids[2].Edges[2].Curve!.Members["Degree"].AsInteger = 3,
            ["orientation"] = b => b.Solids[0].Faces[0].OrientationMatchesSurface = false,
            ["one solid less"] = b => b.Solids.RemoveAt(0),
            ["one primitive more"] = b => b.Primitives.Add(b.Primitives[0])
        };

        foreach (var change in changes)
        {
            var after = Blob();
            change.Value(after);
            GeometryChanges.SameShape(Blob(), after).Should().BeFalse(change.Key);
        }

        GeometryChanges.SameShape(Blob(), Blob()).Should().BeTrue();
    }

    /// <summary>1.0 and 1.00000016 are joined by a number between them, but are still not one number.</summary>
    [Fact]
    public void A_chain_of_close_numbers_does_not_hide_a_difference()
    {
        static GeometryBlob Numbers(double last) => new GeometryBlob { Primitives = { Primitive("T", ("a", V(1, 1.00000008, last))) } };

        GeometryChanges.SameShape(Numbers(1), Numbers(1.00000016)).Should().BeFalse();
        GeometryChanges.SameShape(Numbers(1), Numbers(1.00000008)).Should().BeTrue();
    }

    private static NodeGeometry Placed(double x, double scale = 1)
    {
        var placement = new TransformDef { Origin = P(x, 0, 0), BasisX = P(1, 0, 0), BasisY = P(0, 1, 0), BasisZ = P(0, 0, 1), Scale = scale };
        return new NodeGeometry { Shapes = { new PlacedShape { Shape = "s", Placement = placement, PlacementHash = GeometryHasher.Placement(placement) } } };
    }

    [Fact]
    public void Noise_is_not_a_move_once_the_numbers_are_compared()
    {
        // Either side of a rounding boundary of the hash.
        NodeGeometry before = Placed(10.0000000004), after = Placed(10.0000000006);
        before.Shapes[0].PlacementHash.Should().NotBe(after.Shapes[0].PlacementHash);
        var shapes = new Dictionary<string, GeometryBlob> { ["s"] = Blob() };

        GeometryChanges.Classify(before, after).Should().Be(GeometryChange.Moved);
        GeometryChanges.Classify(before, after, shapes, shapes).Should().Be(GeometryChange.Unchanged);
        GeometryChanges.Classify(before, Placed(10.0000002), shapes, shapes).Should().Be(GeometryChange.Moved);
        GeometryChanges.Classify(Placed(1), Placed(1, 1.0000002), shapes, shapes).Should().Be(GeometryChange.Moved);
    }

    [Fact]
    public void The_order_of_the_shapes_does_not_decide()
    {
        var random = new Random(3);
        var all = (from shape in "stu" from place in "pqr" select $"{shape}{place}").ToList();
        for (var i = 0; i < 500; i++)
        {
            var before = Enumerable.Range(0, random.Next(1, 5)).Select(_ => all[random.Next(all.Count)]).ToList();
            var after = Enumerable.Range(0, random.Next(1, 5)).Select(_ => all[random.Next(all.Count)]).ToList();
            var expected = GeometryChanges.Classify(Node(before.ToArray()), Node(after.ToArray()));
            for (var j = 0; j < 5; j++)
            {
                GeometryChanges.Classify(Node(Shuffled(before, random).ToArray()), Node(Shuffled(after, random).ToArray()))
                    .Should().Be(expected, "{0} -> {1}", string.Join(" ", before), string.Join(" ", after));
            }
        }

        GeometryChanges.Classify(Node("sp", "tq"), Node("uq", "tp")).Should().Be(GeometryChange.ShapeChanged);
    }

    /// <summary>"s" is close to both others, which are not close to each other: pairing it with the first that fits is wrong.</summary>
    [Fact]
    public void A_pairing_is_found_where_one_shape_fits_several()
    {
        static GeometryBlob Number(double x) => new GeometryBlob { Primitives = { Primitive("T", ("a", V(x))) } };
        var shapes = new Dictionary<string, GeometryBlob> { ["s"] = Number(1), ["t"] = Number(1.00000008), ["u"] = Number(0.99999992), ["v"] = Number(1.00000005) };

        // s fits t and u, v fits t only.
        GeometryChanges.Classify(Node("sp", "vp"), Node("tp", "up"), shapes, shapes).Should().Be(GeometryChange.Unchanged);
        GeometryChanges.Classify(Node("vp", "sp"), Node("tp", "up"), shapes, shapes).Should().Be(GeometryChange.Unchanged);
        GeometryChanges.Classify(Node("sp", "vp"), Node("up", "up"), shapes, shapes).Should().Be(GeometryChange.ShapeChanged);
    }

    [Fact]
    public void Shared_vertices_are_not_part_of_a_mesh()
    {
        static MeshDef Square(double x, bool split)
        {
            var mesh = new MeshDef { Vertices = { P(0, 0, 0), P(1, 0, 0), P(x, 1, 0), P(0, 1, 0) }, Triangles = { 0, 1, 2, 0, 2, 3 } };
            if (split)
                (mesh.Vertices, mesh.Triangles) = (mesh.Triangles.Select(i => mesh.Vertices[i]).ToList(), Enumerable.Range(0, 6).ToList());
            return mesh;
        }

        static GeometryBlob Free(MeshDef mesh) => new GeometryBlob { Meshes = { mesh } };

        static GeometryBlob Face(MeshDef mesh)
        {
            var cube = Cube();
            cube.Faces[0] = new FaceDef { OrientationMatchesSurface = true, Loops = cube.Faces[0].Loops, Mesh = mesh };
            return new GeometryBlob { Solids = { cube } };
        }

        foreach (var blob in new Func<MeshDef, GeometryBlob>[] { Free, Face })
        {
            GeometryHasher.Shape(blob(Square(1, true))).Should().Be(GeometryHasher.Shape(blob(Square(1, false))));
            GeometryChanges.SameShape(blob(Square(1, false)), blob(Square(1, true))).Should().BeTrue();
            GeometryChanges.SameShape(blob(Square(1, false)), blob(Square(1.000001, true))).Should().BeFalse();
        }
    }
}
