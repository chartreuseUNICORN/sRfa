using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

public class CoverageCountTests
{
    private readonly CoverageCount _count = new();
    private readonly List<string> _warnings = [];
    private readonly List<string> _leftOut = [];

    private void Add(string key, string className) => _count.Add(() => key, () => className);

    private CaptureCoverage Finish(Dictionary<string, Node> nodes, params string[] geometryOnly) =>
        _count.Finish(nodes, geometryOnly.Contains, [new NotCapturedArea { Area = "a", Reason = "r" }], _leftOut, _warnings);

    private static ClassCoverage Counts(int present, int captured = 0, int geometryOnly = 0, int stub = 0) =>
        new() { Present = present, Captured = captured, GeometryOnly = geometryOnly, Stub = stub };

    [Fact]
    public void Every_element_is_counted_once_under_what_the_capture_holds_of_it()
    {
        foreach (var key in new[] { "w1", "w2", "w3", "w4" }) Add(key, "Wall");
        Add("v", "View");

        var coverage = Finish(new Dictionary<string, Node>
        {
            ["w1"] = new() { Class = "Wall" }, ["w2"] = new() { Class = "Wall" }, ["w3"] = new() { Class = "Wall", Stub = true }
        }, "w2");

        coverage.Classes.Should().BeEquivalentTo(new Dictionary<string, ClassCoverage> { ["Wall"] = Counts(4, 1, 1, 1), ["View"] = Counts(1) });
        coverage.Classes["Wall"].OutOfScope().Should().Be(1);
        coverage.NotCaptured.Should().ContainSingle().Which.Area.Should().Be("a");
        _warnings.Should().BeEmpty();
    }

    [Fact]
    public void Categories_and_units_are_not_elements()
    {
        var coverage = Finish(new Dictionary<string, Node>
        {
            ["c"] = new() { Class = "Autodesk.Revit.DB.Category" }, ["s"] = new() { Class = "Autodesk.Revit.DB.Category", Stub = true },
            ["Document:Units"] = new() { Class = "Autodesk.Revit.DB.Units" }
        });

        coverage.Classes.Should().BeEmpty();
        _warnings.Should().BeEmpty();
    }

    [Fact]
    public void An_element_that_cannot_be_read_does_not_stop_the_count()
    {
        _count.Add(() => "x", () => throw new InvalidOperationException());
        _count.Add(() => "y", () => null);
        _count.Add(() => throw new InvalidOperationException(), () => "Wall");
        Add("w", "Wall");

        Finish([]).Classes.Should().BeEquivalentTo(new Dictionary<string, ClassCoverage> { ["Wall"] = Counts(2) });
        _warnings.Should().Equal("coverage: the class of 2 elements could not be read; they are not counted.");
    }

    /// <summary>So the numbers of a capture always add up.</summary>
    [Fact]
    public void A_node_whose_element_was_not_counted_is_added()
    {
        var nodes = new Dictionary<string, Node> { ["w"] = new() { Class = "Wall" } };

        var coverage = Finish(nodes);

        coverage.Classes.Should().BeEquivalentTo(new Dictionary<string, ClassCoverage> { ["Wall"] = Counts(1, 1) });
        _warnings.Should().Equal("coverage: 1 elements have a node but were not found when the document was counted; they were added.");
        DocumentCaptureValidator.Validate(new DocumentCapture { Nodes = nodes, Coverage = coverage }).Should().BeEmpty();
    }

    /// <summary>A node is counted where its element was, so no class can hold more than it has.</summary>
    [Fact]
    public void A_node_with_another_class_name_is_counted_under_the_class_of_the_element()
    {
        Add("w", "Wall");

        Finish(new Dictionary<string, Node> { ["w"] = new() { Class = "HostObject" } }).Classes
            .Should().BeEquivalentTo(new Dictionary<string, ClassCoverage> { ["Wall"] = Counts(1, 1) });
    }

    [Fact]
    public void Methods_that_were_left_out_are_one_more_area_that_names_them()
    {
        _leftOut.AddRange(["B.GetY", "A.CanX", "B.GetY"]);

        var areas = Finish([]).NotCaptured;

        areas.Select(a => a.Area).Should().Equal("a", "methods that are not stored state");
        areas[1].Reason.Should().NotBeNullOrEmpty();
        areas[1].Members.Should().Equal("A.CanX", "B.GetY");
    }
}
