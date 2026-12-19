using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Capture.Project;
using sRvt.Geometry;
using sRvt.Model.Tests;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

public class GeometryNodesTests
{
    private const string Type = "type-1";

    private readonly DocumentCapture _capture = new() { Nodes = { [Type] = new Node { Class = "T", Stub = true } } };
    private readonly GeometryNodes _geometry;

    public GeometryNodesTests()
    {
        _geometry = new GeometryNodes(_capture.Nodes, _capture.Geometry, _capture.Warnings);
    }

    private static GeometryReading Cube(double side, double x, params string[] problems)
    {
        var blob = new GeometryBlob { Solids = { GeometrySamples.Cube(side) } };
        var placement = new TransformDef
        {
            Origin = GeometrySamples.P(x, 0, 0), BasisX = GeometrySamples.P(1, 0, 0),
            BasisY = GeometrySamples.P(0, 1, 0), BasisZ = GeometrySamples.P(0, 0, 1), Scale = 1
        };
        var key = GeometryHasher.Shape(blob);
        return new GeometryReading(
            new NodeGeometry { Shapes = { new PlacedShape { Shape = key, Placement = placement, PlacementHash = GeometryHasher.Placement(placement) } } },
            new Dictionary<string, GeometryBlob> { [key] = blob },
            problems);
    }

    private static GeometryReading Nothing(params string[] problems) => new(null, new Dictionary<string, GeometryBlob>(), problems);

    private static Node NewNode() => new() { Class = "C", Members = { ["GetTypeId"] = ValueNode.FromRef(Type) } };

    [Fact]
    public void Elements_of_one_shape_share_its_blob_and_the_result_is_valid()
    {
        _geometry.Add(() => "a", () => Cube(2, 0), NewNode).Should().BeTrue();
        _geometry.Add(() => "b", () => Cube(2, 5), NewNode).Should().BeTrue();
        _geometry.Add(() => "c", () => Cube(3, 0), NewNode).Should().BeTrue();

        _capture.Geometry.Should().HaveCount(2);
        _capture.Nodes["a"].Geometry!.Shapes[0].Shape.Should().Be(_capture.Nodes["b"].Geometry!.Shapes[0].Shape);
        _capture.Warnings.Should().BeEmpty();
        DocumentCaptureValidator.Validate(_capture).Should().BeEmpty();
        _geometry.Summary().Should().Contain("3 elements").And.Contain("3 placed shapes, 2 distinct");
    }

    [Fact]
    public void An_element_that_already_has_a_node_keeps_it()
    {
        var walked = new Node { Class = "Walked", Members = { ["Name"] = ValueNode.FromString("n") } };
        _capture.Nodes["a"] = walked;

        _geometry.Add(() => "a", () => Cube(2, 0), () => throw new InvalidOperationException("no second node")).Should().BeFalse("no node was added");

        _capture.Nodes["a"].Should().BeSameAs(walked);
        walked.Geometry!.Shapes.Should().ContainSingle();
        walked.Members.Should().ContainKey("Name");
        _capture.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void An_element_without_geometry_gets_no_node_but_its_problems_are_reported()
    {
        _geometry.Add(() => "a", () => Nothing(), NewNode).Should().BeFalse();
        _geometry.Add(() => "b", () => Nothing("It broke."), NewNode).Should().BeFalse();

        _capture.Nodes.Keys.Should().Equal(Type);
        _capture.Warnings.Should().Equal("node b: geometry: It broke.");
    }

    [Fact]
    public void Every_problem_names_its_element_also_when_the_shape_is_shared()
    {
        _geometry.Add(() => "a", () => Cube(2, 0, "p", "q"), NewNode);
        _geometry.Add(() => "b", () => Cube(2, 1, "p"), NewNode);

        _capture.Warnings.Should().Equal("node a: geometry: p", "node a: geometry: q", "node b: geometry: p");
    }

    /// <summary>The message is left out: it can carry ids and text in the UI's language.</summary>
    [Fact]
    public void An_element_that_fails_is_reported_and_the_next_is_read()
    {
        _geometry.Add(() => "a", () => throw new InvalidOperationException("secret"), NewNode).Should().BeFalse();
        _geometry.Add(() => "b", () => Cube(2, 0), () => throw new InvalidOperationException("secret")).Should().BeFalse();
        _geometry.Add(() => "c", () => Cube(3, 0), NewNode).Should().BeTrue();

        _capture.Nodes.Keys.Should().BeEquivalentTo(Type, "c");
        _capture.Geometry.Should().ContainSingle("the shape of an element that is not recorded is not either");
        _capture.Warnings.Should().HaveCount(2);
        _capture.Warnings[0].Should().StartWith("node a: geometry: ").And.Contain("System.InvalidOperationException").And.NotContain("secret");
        _capture.Warnings[1].Should().StartWith("node b: geometry: ").And.Contain("System.InvalidOperationException").And.NotContain("secret");
        DocumentCaptureValidator.Validate(_capture).Should().BeEmpty();
    }

    /// <summary>The message is left out here too, and there is no key to give.</summary>
    [Fact]
    public void An_element_whose_key_cannot_be_read_is_reported_and_the_next_is_read()
    {
        _geometry.Add(() => throw new InvalidOperationException("secret"), () => Cube(2, 0), NewNode).Should().BeFalse();
        _geometry.Add(() => "b", () => Cube(2, 0), NewNode).Should().BeTrue();

        _capture.Nodes.Keys.Should().BeEquivalentTo(Type, "b");
        _capture.Warnings.Should().Equal("geometry: an element whose UniqueId cannot be read: not captured, it failed with System.InvalidOperationException.");
        _geometry.Summary().Should().Contain("1 elements failed");
    }

    private static MeshDef Triangle(double height) => new()
    {
        Vertices = { GeometrySamples.P(0, 0, 0), GeometrySamples.P(1, 0, 0), GeometrySamples.P(0, height, 0) },
        Triangles = { 0, 1, 2 }
    };

    private static GeometryReading WithFallback(double x, double? height)
    {
        var reading = Cube(2, x);
        reading.Blobs.Values.Single().Solids[0].Fallback = height is { } h ? Triangle(h) : null;
        return reading;
    }

    /// <summary>The key leaves the triangles out, so the second element would get the first one's in silence.</summary>
    [Theory]
    [InlineData(1.0, 2.0)]
    [InlineData(1.0, null)]
    public void Two_shapes_with_one_key_but_other_triangles_are_reported_once(double? one, double? other)
    {
        _geometry.Add(() => "a", () => WithFallback(0, one), NewNode);
        _geometry.Add(() => "b", () => WithFallback(1, other), NewNode);
        _geometry.Add(() => "c", () => WithFallback(2, other), NewNode);

        var key = _capture.Geometry.Keys.Should().ContainSingle().Subject;
        _capture.Warnings.Should().ContainSingle().Which.Should().StartWith("geometry: shape " + key).And.Contain("other triangles");
    }

    [Fact]
    public void Which_triangles_are_stored_does_not_depend_on_the_order_of_the_elements()
    {
        double Stored(params double[] heights)
        {
            var capture = new DocumentCapture();
            var geometry = new GeometryNodes(capture.Nodes, capture.Geometry, capture.Warnings);
            for (var i = 0; i < heights.Length; i++)
            {
                var (key, height) = ("e" + i, heights[i]);
                geometry.Add(() => key, () => WithFallback(0, height), NewNode);
            }

            return capture.Geometry.Values.Single().Solids[0].Fallback!.Vertices[2].Y;
        }

        new[] { Stored(1, 2, 3), Stored(3, 2, 1), Stored(2, 3, 1) }.Distinct().Should().ContainSingle();
    }

    /// <summary>The second counts as the same as the first, so what is like the one need not be like the other.</summary>
    [Fact]
    public void Nearly_equal_triangles_do_not_make_the_stored_ones_depend_on_the_order()
    {
        string Stored(params double[] heights)
        {
            var capture = new DocumentCapture();
            var geometry = new GeometryNodes(capture.Nodes, capture.Geometry, capture.Warnings);
            for (var i = 0; i < heights.Length; i++)
            {
                var (key, height) = ("e" + i, heights[i]);
                geometry.Add(() => key, () => WithFallback(0, height), NewNode);
            }

            return CanonicalJson.Serialize(capture.Geometry.Values.Single());
        }

        const double a = 1, b = 1 + 1e-13, c = 2;
        new[] { Stored(a, b, c), Stored(a, c, b), Stored(b, a, c), Stored(b, c, a), Stored(c, a, b), Stored(c, b, a) }
            .Distinct().Should().ContainSingle();
    }

    [Fact]
    public void Equal_triangles_and_noise_below_the_key_are_not_reported()
    {
        _geometry.Add(() => "a", () => WithFallback(0, 1), NewNode);
        _geometry.Add(() => "b", () => WithFallback(1, 1), NewNode);
        _geometry.Add(() => "c", () => WithFallback(2, 1 + 1e-13), NewNode);

        _capture.Warnings.Should().BeEmpty();
    }

    /// <summary>Seen in Snowdon Towers: a number halfway between two that the key rounds to, with noise of 1e-14.</summary>
    [Fact]
    public void Equal_triangles_that_the_key_would_round_apart_are_not_reported()
    {
        _geometry.Add(() => "a", () => WithFallback(0, 1.0000000005 - 1e-14), NewNode);
        _geometry.Add(() => "b", () => WithFallback(1, 1.0000000005 + 1e-14), NewNode);

        _capture.Warnings.Should().BeEmpty();
    }

    /// <summary>What the reader relies on for an edge curve whose members do not recreate it.</summary>
    [Fact]
    public void The_points_of_an_edge_curve_are_part_of_the_key()
    {
        string Key(double? height)
        {
            var cube = GeometrySamples.Cube(2);
            if (height is { } h)
            {
                cube.Edges[0].Curve!.Members["Tessellate"] = ValueNode.FromList(
                    new List<ValueNode> { ValueNode.FromDouble(0), ValueNode.FromDouble(h) }, ordered: true);
            }

            return GeometryHasher.Shape(new GeometryBlob { Solids = { cube } });
        }

        new[] { Key(null), Key(1), Key(2) }.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void A_summary_keeps_the_key_and_the_numbers_and_drops_the_shape()
    {
        var blob = new GeometryBlob { Summary = new GeometrySummary { Volume = 2 }, Solids = { GeometrySamples.EveryKind() } };

        var summary = GeometryNodes.Summaries(new Dictionary<string, GeometryBlob> { ["k"] = blob }).Should().ContainSingle().Which;

        summary.Key.Should().Be("k");
        summary.Value.IsSummaryOnly().Should().BeTrue();
        summary.Value.Summary!.Volume.Should().Be(2);
    }

    [Fact]
    public void The_placements_of_a_summary_list_no_material_for_each_face()
    {
        static PlacedShape Placed(string shape, params string?[]? materials) =>
            new() { Shape = shape, Placement = new TransformDef(), PlacementHash = "p", FaceMaterials = materials?.ToList() };
        var full = new NodeGeometry { Box = new BoxDef(), Shapes = { Placed("a", "m", null), Placed("b", "m"), Placed("c", null) } };

        var summary = GeometryNodes.Summarized(full)!;

        summary.Should().BeEquivalentTo(new NodeGeometry { Box = new BoxDef(), Shapes = { Placed("a"), Placed("b", "m"), Placed("c", null) } });
        full.Shapes[0].FaceMaterials.Should().HaveCount(2, "the reader's own list is not changed");
        GeometryNodes.Summarized(null).Should().BeNull();
    }
}
