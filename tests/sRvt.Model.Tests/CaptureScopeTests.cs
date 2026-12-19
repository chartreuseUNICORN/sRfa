using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary>The optional <c>scope</c> section, and captures that hold a summary of each shape and not the shape.</summary>
public class CaptureScopeTests
{
    private static List<string> Problems(Action<DocumentCapture> change)
    {
        var capture = SampleCapture.Populated();
        change(capture);
        return DocumentCaptureValidator.Validate(capture);
    }

    /// <summary>What a capture at level summary holds of the same document.</summary>
    private static DocumentCapture Summarized()
    {
        var capture = SampleCapture.Populated();
        capture.Geometry = capture.Geometry.ToDictionary(g => g.Key, g => new GeometryBlob { Summary = g.Value.Summary });
        foreach (var shape in capture.Nodes.Values.SelectMany(n => n.Geometry?.Shapes ?? []).Where(s => s.FaceMaterials is { Count: > 1 }))
            shape.FaceMaterials = [];
        capture.Scope!.Geometry = GeometryLevels.Summary;
        return capture;
    }

    [Fact]
    public void A_summary_is_valid_and_lists_no_material_for_each_face()
    {
        SampleCapture.Populated().Nodes.Values.Should().Contain(
            n => n.Geometry != null && n.Geometry.Shapes.Any(s => s.FaceMaterials != null && s.FaceMaterials.Count > 1), "the sample has to test this");
        var summarized = Summarized();
        DocumentCaptureValidator.Validate(summarized).Should().BeEmpty();

        summarized.Nodes.Values.SelectMany(n => n.Geometry?.Shapes ?? []).First(s => s.FaceMaterials is { Count: 0 }).FaceMaterials = [null, null];
        DocumentCaptureValidator.Validate(summarized).Should().ContainSingle().Which.Should().Contain("has 2 faceMaterials", "readers of version 1 expect a list to fit its faces");

        Problems(c => c.Nodes.Values.SelectMany(n => n.Geometry?.Shapes ?? []).First(s => s.FaceMaterials is { Count: > 1 }).FaceMaterials = [])
            .Should().ContainSingle("a full shape has faces to list");
    }

    [Fact]
    public void The_level_says_what_the_shapes_hold()
    {
        Problems(c => c.Scope!.Geometry = GeometryLevels.None).Should().Equal("scope.geometry is 'none', but there are 1 geometry entries.");
        Problems(c => c.Scope!.Geometry = GeometryLevels.Summary).Should().Equal("scope.geometry is 'summary', but 1 geometry entries hold a shape.");
        Problems(c => c.Scope!.Geometry = "fine").Should().Equal("scope.geometry is 'fine'; it is 'none', 'summary' or 'full'.");
        Problems(c => c.Scope!.Geometry = null).Should().ContainSingle();

        var summarized = Summarized();
        summarized.Scope!.Geometry = GeometryLevels.Full;
        DocumentCaptureValidator.Validate(summarized).Should().Equal("scope.geometry is 'full', but 1 geometry entries are only a summary.");
        summarized.Scope = null;
        DocumentCaptureValidator.Validate(summarized).Should().BeEmpty("without a scope the file says nothing of the level");
    }

    [Fact]
    public void A_selection_selects_something()
    {
        Problems(c => c.Scope!.Selection = new ScopeSelection()).Should().Equal("scope.selection has no list.");
        Problems(c => c.Scope!.Selection!.Views = []).Should().Equal("scope.selection.views is empty, which would select nothing.");
        Problems(c => c.Scope!.Selection!.Classes = [" "]).Should().Equal("scope.selection.classes has an entry without a name.");
    }

    [Fact]
    public void A_shape_equals_its_own_summary_by_content_and_not_as_a_file()
    {
        var full = SampleCapture.Populated();
        foreach (var shape in full.Nodes.Values.SelectMany(n => n.Geometry?.Shapes ?? []))
            shape.FaceMaterials = null;
        var summary = DocumentCaptureFile.Parse(CanonicalJson.Serialize(full));
        summary.Geometry = summary.Geometry.ToDictionary(g => g.Key, g => new GeometryBlob { Summary = g.Value.Summary });

        DocumentCaptureComparer.Content.Equals(full, summary).Should().BeTrue();
        DocumentCaptureComparer.Content.Equals(summary, full).Should().BeTrue();
        DocumentCaptureComparer.Instance.Equals(full, summary).Should().BeFalse();
        DocumentCaptureComparer.Content.GetHashCode(full).Should().Be(DocumentCaptureComparer.Content.GetHashCode(summary));

        summary.Geometry = summary.Geometry.ToDictionary(g => "another", g => g.Value);
        DocumentCaptureComparer.Content.Equals(full, summary).Should().BeFalse();
    }

    /// <summary>The materials may have changed from [m1, m2] to [m1, m3]; the summary cannot say.</summary>
    [Fact]
    public void Materials_that_a_summary_leaves_out_are_never_reported_as_unchanged()
    {
        static NodeGeometry Node(params string?[]? materials) =>
            new() { Shapes = { new PlacedShape { Shape = "s", PlacementHash = "p", FaceMaterials = materials?.ToList() } } };
        static DocumentCapture Holding(NodeGeometry geometry) => new() { Nodes = { ["n"] = new Node { Geometry = geometry } } };
        var (full, summary, shapes) = (Node("m1", "m2"), Node(), new Dictionary<string, GeometryBlob>());

        GeometryChanges.Classify(full, summary).Should().Be(GeometryChange.MaterialsNotCompared);
        GeometryChanges.Classify(summary, full, shapes, shapes).Should().Be(GeometryChange.MaterialsNotCompared);
        GeometryChanges.Classify(summary, summary).Should().Be(GeometryChange.MaterialsNotCompared);
        GeometryChanges.Classify(Node("m1"), Node(null)).Should().Be(GeometryChange.Unchanged, "both say what they have, and the caller compares it");

        DocumentCaptureComparer.Content.Equals(Holding(full), Holding(summary)).Should().BeFalse("yes would claim that nothing changed");
        DocumentCaptureComparer.Content.Equals(Holding(Node()), Holding(Node())).Should().BeTrue("the captures hold the same");
    }

    /// <summary>Two summaries hold the same nothing, which is not the same shape.</summary>
    [Fact]
    public void Where_a_shape_is_only_a_summary_the_hash_decides()
    {
        GeometryBlob Summary() => new() { Summary = new GeometrySummary { Volume = 1 } };
        static NodeGeometry Node(string shape) => new() { Shapes = { new PlacedShape { Shape = shape, PlacementHash = "p" } } };
        var before = new Dictionary<string, GeometryBlob> { ["a"] = Summary() };
        var after = new Dictionary<string, GeometryBlob> { ["a"] = Summary(), ["b"] = Summary() };

        GeometryChanges.Classify(Node("a"), Node("b"), before, after).Should().Be(GeometryChange.ShapeChanged);
        GeometryChanges.Classify(Node("a"), Node("a"), before, after).Should().Be(GeometryChange.Unchanged);
        GeometryChanges.SameShape(Summary(), Summary()).Should().BeFalse();
    }

    [Fact]
    public void Only_a_blob_with_nothing_but_a_summary_is_one()
    {
        new GeometryBlob { Summary = new GeometrySummary() }.IsSummaryOnly().Should().BeTrue();
        new GeometryBlob().IsSummaryOnly().Should().BeFalse();
        SampleCapture.Populated().Geometry.Values.Should().OnlyContain(b => !b.IsSummaryOnly());
    }
}
