using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using sRvt.Capture.Project;
using sRvt.Model.Tests;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

public class CaptureDifferenceTests
{
    private static Node Placed(double x, string shape = "s", string? material = null, string name = "n")
    {
        var placement = new TransformDef
        {
            Origin = GeometrySamples.P(x, 0, 0), BasisX = GeometrySamples.P(1, 0, 0),
            BasisY = GeometrySamples.P(0, 1, 0), BasisZ = GeometrySamples.P(0, 0, 1), Scale = 1
        };
        return new Node
        {
            Name = name,
            Geometry = new NodeGeometry
            {
                Shapes =
                {
                    new PlacedShape
                    {
                        Shape = shape, Placement = placement, PlacementHash = GeometryHasher.Placement(placement),
                        FaceMaterials = material is null ? null : new List<string?> { material }
                    }
                },
                Box = new BoxDef { Min = GeometrySamples.P(x, 0, 0), Max = GeometrySamples.P(x + 1, 1, 1) }
            }
        };
    }

    [Fact]
    public void Changed_added_and_removed_nodes_are_named()
    {
        var before = new DocumentCapture { Nodes = { ["same"] = Placed(0), ["moved"] = Placed(0), ["gone"] = new Node() } };
        var after = new DocumentCapture { Nodes = { ["same"] = Placed(0), ["moved"] = Placed(1), ["new"] = new Node() } };

        CaptureDifference.Nodes(before, after).Should().Equal("gone", "moved", "new");
        CaptureDifference.Nodes(before, before).Should().BeEmpty();
    }

    [Fact]
    public void Changed_added_and_removed_shapes_are_named()
    {
        GeometryBlob Blob(double side) => new() { Solids = { GeometrySamples.Cube(side) } };
        var before = new DocumentCapture { Geometry = { ["same"] = Blob(1), ["changed"] = Blob(1), ["gone"] = Blob(1) } };
        var after = new DocumentCapture { Geometry = { ["same"] = Blob(1), ["changed"] = Blob(2), ["new"] = Blob(1) } };

        CaptureDifference.Shapes(before, after).Should().Equal("changed", "gone", "new");
    }

    [Fact]
    public void A_move_changes_nothing_besides_the_placement()
    {
        CaptureDifference.BesidesPlacement(Placed(0), Placed(1)).Should().BeNull();
    }

    [Theory]
    [InlineData("shape")]
    [InlineData("material")]
    [InlineData("name")]
    [InlineData("nothing")]
    [InlineData("geometry")]
    public void Anything_else_is_not_a_move(string what)
    {
        var after = what switch
        {
            "shape" => Placed(1, shape: "other"),
            "material" => Placed(1, material: "m"),
            "name" => Placed(1, name: "other"),
            "nothing" => Placed(0),
            _ => new Node { Name = "n" }
        };

        CaptureDifference.BesidesPlacement(Placed(0), after).Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void The_size_is_given_as_written_without_indentation_and_zipped()
    {
        var text = CanonicalJson.Serialize(new DocumentCapture { Source = "é<>", Nodes = { ["a"] = Placed(0.1) } });

        var size = CaptureSize.Of(Encoding.UTF8.GetBytes(text));

        size.Indented.Should().Be(Encoding.UTF8.GetByteCount(text));
        // No string in it has a space, so this is all that indentation adds.
        size.Compact.Should().Be(Encoding.UTF8.GetByteCount(text.Replace(" ", "").Replace("\n", "")));
        size.IndentedZipped.Should().BeInRange(1, size.Indented - 1);
        size.CompactZipped.Should().BeInRange(1, size.Compact - 1);
    }

    [Fact]
    public void Warnings_that_only_one_capture_has_are_given_with_repeats()
    {
        var before = new DocumentCapture { Warnings = { "a", "b", "b" } };
        var after = new DocumentCapture { Warnings = { "b", "c", "a" } };

        CaptureDifference.Warnings(before, after).Should().Equal("b", "c");
        CaptureDifference.Warnings(before, before).Should().BeEmpty();
    }

    [Fact]
    public void Display_text_is_not_a_difference()
    {
        static DocumentCapture Capture(string display) => new()
        {
            Nodes = { ["a"] = new Node { Parameters = { new ParameterEntry { Key = "K", Value = ValueNode.FromDouble(1), Display = display } } } }
        };

        CaptureDifference.Nodes(Capture("1 ft"), Capture("305 mm")).Should().BeEmpty();
    }
}
