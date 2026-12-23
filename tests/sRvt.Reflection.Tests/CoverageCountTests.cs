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
    public void What_belongs_to_the_document_is_not_an_element()
    {
        var coverage = Finish(new Dictionary<string, Node>
        {
            ["c"] = new() { Class = "Autodesk.Revit.DB.Category" }, ["s"] = new() { Class = "Autodesk.Revit.DB.Category", Stub = true },
            ["Document"] = new() { Class = "Autodesk.Revit.DB.Document" }, ["Workset:1"] = new() { Class = "Autodesk.Revit.DB.Workset" },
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

    /// <summary>Only what the capture ran into: a denied member of a class that the document has none of is not missing.</summary>
    [Fact]
    public void What_the_manifest_excludes_and_denies_becomes_an_area_with_the_members_met()
    {
        var manifest = ScopeManifest.Parse("""
            {
              "roots": [ { "source": "elements" } ],
              "notCaptured": [ { "area": "a", "reason": "r" } ],
              "excluded": [ { "area": "b", "class": "Wall", "reason": "s" } ],
              "deniedMembers": [
                { "area": "c", "reason": "t", "members": [ "T.Y", "X", "T.Z" ] },
                { "area": "d", "reason": "u", "members": [ "T.W" ] }
              ]
            }
            """);
        var denied = new Dictionary<string, SortedSet<string>> { ["X"] = ["N.U.X", "N.T.X"], ["T.Y"] = ["N.T.Y"] };

        CoverageCount.Areas(manifest, denied, []).Should().BeEquivalentTo(new[]
        {
            new NotCapturedArea { Area = "a", Reason = "r" },
            new NotCapturedArea { Area = "b", Reason = "s" },
            new NotCapturedArea { Area = "c", Reason = "t", Members = ["N.T.X", "N.T.Y", "N.U.X"] }
        }, o => o.WithStrictOrdering());

        manifest.Roots.Clear();
        CoverageCount.Areas(manifest, denied, []).Select(a => a.Area).Should().Equal(["a", "c"], "nothing is excluded from a capture that never looks for every element");
    }

    [Fact]
    public void Members_whose_objects_were_not_opened_are_one_more_area()
    {
        var area = CoverageCount.Areas(ScopeManifest.Parse("{ }"), new Dictionary<string, SortedSet<string>>(), ["N.T.Y", "N.T.X"])
            .Should().ContainSingle().Subject;

        area.Area.Should().Be("objects that are not of the model");
        area.Reason.Should().NotBeNullOrEmpty();
        area.Members.Should().Equal("N.T.X", "N.T.Y");
    }

    private static ScopeManifest Elsewhere(string geometry) => ScopeManifest.Parse($$"""
        {
          "geometry": "{{geometry}}",
          "notCaptured": [ { "area": "a", "reason": "r", "members": [ "N.T.GetNamed" ] } ],
          "capturedElsewhere": [
            { "member": "T.Parameter", "reason": "s" },
            { "member": "N.T.GetFull", "reason": "s" },
            { "member": "T.Geometry", "reason": "s", "onlyWithGeometry": true }
          ]
        }
        """);

    private static List<NotCapturedArea> Skipped(ScopeManifest manifest, params string[] skipped)
    {
        var areas = CoverageCount.Areas(manifest, new Dictionary<string, SortedSet<string>>(), ["N.T.GetClosed"]);
        CoverageCount.AddSkipped(areas, manifest, skipped, ["N.T.GetLeftOut"]);
        return areas;
    }

    /// <summary>The order of the areas is part of what makes two captures equal.</summary>
    [Fact]
    public void Members_that_need_an_argument_are_one_more_area_before_the_methods_left_out()
    {
        _leftOut.Add("N.T.GetLeftOut");
        var areas = _count.Finish(new Dictionary<string, Node>(), _ => false,
            Skipped(Elsewhere("full"), "N.T.GetY", "N.T.GetX", "N.T.GetY", "N.T.a"), _leftOut, _warnings).NotCaptured!;

        areas.Select(a => a.Area).Should().Equal(
            "a", "objects that are not of the model", "members that need an argument", "methods that are not stored state");
        areas[2].Reason.Should().Contain("argument").And.EndWith(".");
        areas[2].Members.Should().Equal("N.T.GetX", "N.T.GetY", "N.T.a");
    }

    [Fact]
    public void A_member_that_another_area_names_or_that_is_captured_elsewhere_is_not_listed_as_one_that_needs_an_argument()
    {
        string[] known = ["N.T.GetNamed", "N.T.GetClosed", "N.T.GetLeftOut", "N.T.Parameter", "N.T.GetFull", "N.T.Geometry"];

        Skipped(Elsewhere("full"), known).Should().HaveCount(2, "nothing is left to list");
        Skipped(Elsewhere("summary"), known).Should().HaveCount(2);
        Skipped(Elsewhere("none"), known)[2].Members.Should().Equal(["N.T.Geometry"], "this capture has no geometry");
        Skipped(Elsewhere("full"), "N.OtherT.Parameter", "M.N.T.GetFullName")[2].Members.Should().Equal("M.N.T.GetFullName", "N.OtherT.Parameter");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_checked_in_manifests_say_where_the_parameters_and_the_geometry_of_an_element_are(bool wide)
    {
        var manifest = wide ? ScopeManifest.LoadWide() : ScopeManifest.LoadDefault();
        string[] skipped =
        [
            "Autodesk.Revit.DB.Element.Geometry", "Autodesk.Revit.DB.Element.GetEntity", "Autodesk.Revit.DB.Element.GetMaterialArea",
            "Autodesk.Revit.DB.Element.GetParameter", "Autodesk.Revit.DB.Element.GetParameters",
            "Autodesk.Revit.DB.Element.LookupParameter", "Autodesk.Revit.DB.Element.Parameter"
        ];

        Skipped(manifest, skipped).Last().Members.Should().Equal("Autodesk.Revit.DB.Element.GetMaterialArea");
        manifest.Geometry = GeometryLevel.None;
        Skipped(manifest, skipped).Last().Members.Should().Equal("Autodesk.Revit.DB.Element.Geometry", "Autodesk.Revit.DB.Element.GetMaterialArea");
    }
}
