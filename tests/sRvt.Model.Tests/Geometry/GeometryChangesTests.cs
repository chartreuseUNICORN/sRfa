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
}
