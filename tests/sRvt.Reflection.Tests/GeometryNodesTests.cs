using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Capture.Project;
using sRvt.Model.Tests;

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
        _geometry.Add("a", () => Cube(2, 0), NewNode).Should().BeTrue();
        _geometry.Add("b", () => Cube(2, 5), NewNode).Should().BeTrue();
        _geometry.Add("c", () => Cube(3, 0), NewNode).Should().BeTrue();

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

        _geometry.Add("a", () => Cube(2, 0), () => throw new InvalidOperationException("no second node")).Should().BeFalse("no node was added");

        _capture.Nodes["a"].Should().BeSameAs(walked);
        walked.Geometry!.Shapes.Should().ContainSingle();
        walked.Members.Should().ContainKey("Name");
        _capture.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void An_element_without_geometry_gets_no_node_but_its_problems_are_reported()
    {
        _geometry.Add("a", () => Nothing(), NewNode).Should().BeFalse();
        _geometry.Add("b", () => Nothing("It broke."), NewNode).Should().BeFalse();

        _capture.Nodes.Keys.Should().Equal(Type);
        _capture.Warnings.Should().Equal("node b: geometry: It broke.");
    }

    [Fact]
    public void Every_problem_names_its_element_also_when_the_shape_is_shared()
    {
        _geometry.Add("a", () => Cube(2, 0, "p", "q"), NewNode);
        _geometry.Add("b", () => Cube(2, 1, "p"), NewNode);

        _capture.Warnings.Should().Equal("node a: geometry: p", "node a: geometry: q", "node b: geometry: p");
    }

    /// <summary>The message is left out: it can carry ids and text in the UI's language.</summary>
    [Fact]
    public void An_element_that_fails_is_reported_and_the_next_is_read()
    {
        _geometry.Add("a", () => throw new InvalidOperationException("secret"), NewNode).Should().BeFalse();
        _geometry.Add("b", () => Cube(2, 0), () => throw new InvalidOperationException("secret")).Should().BeFalse();
        _geometry.Add("c", () => Cube(3, 0), NewNode).Should().BeTrue();

        _capture.Nodes.Keys.Should().BeEquivalentTo(Type, "c");
        _capture.Geometry.Should().ContainSingle("the shape of an element that is not recorded is not either");
        _capture.Warnings.Should().HaveCount(2);
        _capture.Warnings[0].Should().StartWith("node a: geometry: ").And.Contain("System.InvalidOperationException").And.NotContain("secret");
        _capture.Warnings[1].Should().StartWith("node b: geometry: ").And.Contain("System.InvalidOperationException").And.NotContain("secret");
        DocumentCaptureValidator.Validate(_capture).Should().BeEmpty();
    }
}
