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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_part_is_checked_without_the_rest_of_the_whole(bool disk)
    {
        var whole = new DocumentCapture
        {
            Nodes =
            {
                ["one"] = new Node { Class = "Wall", Name = "1" }, ["two"] = new Node { Class = "Wall", Name = "2" },
                ["category"] = new Node { Class = "Autodesk.Revit.DB.Category", Name = "c" },
                ["Document"] = new Node { Class = "Autodesk.Revit.DB.Document" }, ["Workset:1"] = new Node { Class = "Autodesk.Revit.DB.Workset" }
            }
        };
        var part = new DocumentCapture { Nodes = { ["one"] = whole.Nodes["one"], ["category"] = whole.Nodes["category"], ["Document"] = whole.Nodes["Document"], ["Workset:1"] = whole.Nodes["Workset:1"], ["two"] = new Node { Stub = true } } };

        DocumentCapture kept;
        using (var spool = disk ? NodeSpool.OnDisk() : NodeSpool.InMemory())
        {
            foreach (var pair in whole.Nodes)
                spool.Add(pair.Key, pair.Value);
            kept = CaptureDifference.WhatPartNeeds(spool, ["one"]);
        }

        kept.Nodes.Keys.Should().BeEquivalentTo("one", "category", "Document", "Workset:1");
        CaptureDifference.Part(kept, part, ["one"]).Should().BeEmpty();
        part.Nodes["one"] = new Node { Class = "Wall", Name = "other" };
        CaptureDifference.Part(kept, part, ["one"]).Should().ContainSingle();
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
    public void A_move_between_summaries_without_materials_is_not_known_to_be_only_a_move()
    {
        var (before, after) = (Placed(0), Placed(1));
        before.Geometry!.Shapes[0].FaceMaterials = [];
        after.Geometry!.Shapes[0].FaceMaterials = [];

        CaptureDifference.BesidesPlacement(before, after).Should().Contain("could not be compared");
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

    private static DocumentCapture Nodes(params (string Key, Node Node)[] nodes) =>
        new() { Nodes = nodes.ToDictionary(n => n.Key, n => n.Node) };

    [Fact]
    public void A_part_is_the_same_as_in_the_whole_and_reads_nothing_else()
    {
        static Node Read(string name) => new() { Class = "Wall", Name = name };
        static Node Stub(string name) => new() { Class = "Wall", Name = name, Stub = true };
        static Node Category() => new() { Class = "Autodesk.Revit.DB.Category", Name = "c" };
        var whole = Nodes(("a", Read("a")), ("b", Read("b")), ("c", Category()));

        CaptureDifference.Part(whole, Nodes(("a", Read("a")), ("b", Stub("b")), ("c", Category())), ["a"]).Should().BeEmpty();
        CaptureDifference.Part(whole, Nodes(("a", Read("x"))), ["a"]).Should().Equal("'a' is not the same in the capture of everything.");
        CaptureDifference.Part(whole, Nodes(("a", Stub("a"))), ["a"]).Should().Equal("'a' was selected and is not read.");
        CaptureDifference.Part(whole, Nodes(), ["a"]).Should().Equal("'a' was selected and is not read.");
        CaptureDifference.Part(whole, Nodes(("a", Read("a")), ("b", Read("b"))), ["a"]).Should().Equal("'b' is read and was not selected.");
    }

    [Fact]
    public void Differences_are_counted_by_class_and_member()
    {
        static Node Wall(int width, string mark) => new()
        {
            Class = "Wall",
            Members = { ["Width"] = ValueNode.FromInteger(width), ["Same"] = ValueNode.Null() },
            Parameters = { new ParameterEntry { Kind = "builtIn", Key = "MARK", Value = ValueNode.FromString(mark) } }
        };
        var before = Nodes(("a", Wall(1, "x")), ("b", Wall(1, "x")), ("c", new Node { Class = "Door", Name = "n" }), ("gone", new Node { Class = "Door" }));
        var after = Nodes(("a", Wall(2, "x")), ("b", Wall(2, "y")), ("c", new Node { Class = "Door", Name = "m" }));

        CaptureDifference.Places(before, after).Should().Equal(
            "2 x Wall.Width, such as a", "1 x Door (class, category, name or stub), such as c",
            "1 x Door (only in one), such as gone", "1 x Wall parameter builtIn MARK, such as b");
        CaptureDifference.Places(before, before).Should().BeEmpty();
    }

    [Fact]
    public void A_spec_that_only_one_capture_recorded_is_not_a_difference_and_is_named_where_bytes_are_explained()
    {
        static DocumentCapture Capture(string? spec, double value) => Nodes(("a", new Node
        {
            Class = "Wall",
            Parameters = { new ParameterEntry { Kind = "builtIn", Key = "WIDTH", StorageType = "Double", Spec = spec, Value = ValueNode.FromDouble(value) } }
        }));

        CaptureDifference.Nodes(Capture(null, 1), Capture("a:length-1.0.0", 1)).Should().BeEmpty();
        CaptureDifference.Places(Capture(null, 1), Capture("a:length-1.0.0", 1)).Should().Equal("1 x Wall parameter builtIn WIDTH (only its spec), such as a");
        CaptureDifference.Places(Capture(null, 1), Capture("a:length-1.0.0", 2)).Should().Equal("1 x Wall parameter builtIn WIDTH, such as a");
    }

    [Fact]
    public void Keys_are_spread_evenly()
    {
        CaptureDifference.Spread(["d", "a", "c", "b", "f", "e"], 3).Should().Equal("a", "c", "e");
        CaptureDifference.Spread(["b", "a"], 3).Should().Equal("a", "b");
    }
}
