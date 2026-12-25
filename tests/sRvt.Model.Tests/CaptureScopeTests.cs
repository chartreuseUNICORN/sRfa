using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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

    // ---- scope.rebuildTested in version 2 ----

    /// <summary>The sample, its shapes not tested by rebuilding.</summary>
    private static DocumentCapture Untested()
    {
        var capture = SampleCapture.Populated();
        capture.Scope!.RebuildTested = false;
        return capture;
    }

    [Fact]
    public void Version_2_writes_untested_shapes_in_scope_and_every_reader_reads_them()
    {
        using var folder = new Folder();
        var path = folder.In("untested.project.json");
        DocumentCaptureFile.Save(Untested(), path);
        var text = File.ReadAllText(path);

        text.Should().Contain("\"schemaVersion\":2").And.Contain("\"rebuildTested\":false");
        DocumentCaptureFile.Read(path).Scope!.RebuildTested.Should().BeFalse();
        DocumentCaptureFile.Parse(text).Scope!.RebuildTested.Should().BeFalse();
        using (var source = CaptureFileSource.Open(path, folder.Path))
            source.Envelope.Scope!.RebuildTested.Should().BeFalse();
        DocumentCaptureValidator.ValidateFile(path).Should().BeEmpty();
        DocumentCaptureValidator.TryValidateFile(path, out var streamed).Should().BeTrue();
        streamed.Should().BeEmpty();

        // Absent says tested, as in every capture before the field.
        DocumentCaptureFile.Save(SampleCapture.Populated(), folder.In("tested.project.json"));
        File.ReadAllText(folder.In("tested.project.json")).Should().NotContain("rebuildTested");
        DocumentCaptureFile.Read(folder.In("tested.project.json")).Scope!.RebuildTested.Should().BeNull();
    }

    [Theory]
    [InlineData("\"rebuildTested\":true", "\"full\"", "scope.rebuildTested is true; it is false or absent.")]
    [InlineData("\"rebuildTested\":false", "\"summary\"", "scope.rebuildTested is false, but scope.geometry is 'summary'; it is only with 'full'.")]
    public void Both_validators_check_untested_shapes_in_version_2_as_in_version_1(string field, string level, string problem)
    {
        using var folder = new Folder();
        var path = folder.In("untested.project.json");
        DocumentCaptureFile.Save(Untested(), path);
        var text = File.ReadAllText(path);
        text = text.Replace("\"rebuildTested\":false", field).Replace("\"geometry\":\"full\"", "\"geometry\":" + level);
        File.WriteAllText(path, text);

        DocumentCaptureValidator.ValidateFile(path).Should().Contain(problem);
        DocumentCaptureValidator.TryValidateFile(path, out var streamed).Should().BeTrue();
        streamed.Should().Contain(problem);

        // And in version 1, in the same words.
        var v1 = Untested();
        v1.Scope!.RebuildTested = field.EndsWith("true", StringComparison.Ordinal);
        if (level == "\"summary\"") v1.Scope.Geometry = GeometryLevels.Summary;
        DocumentCaptureValidator.Validate(v1).Should().Contain(problem);
    }

    [Fact]
    public void Upgrade_keeps_untested_shapes_and_a_reduction_below_full_drops_them_in_version_2()
    {
        using var folder = new Folder();
        var v1 = Untested();
        v1.SchemaVersion = 1;
        var source = folder.In("v1.project.json");
        File.WriteAllText(source, CanonicalJson.Serialize(v1));
        File.ReadAllText(source).Should().Contain("\"schemaVersion\": 1").And.Contain("\"rebuildTested\": false");

        // Upgrade, a part at a time and whole.
        DocumentCaptureFile.SaveFile(source, folder.In("streamed.project.json"));
        DocumentCaptureFile.SaveText(File.ReadAllText(source), folder.In("whole.project.json"));
        foreach (var upgraded in new[] { folder.In("streamed.project.json"), folder.In("whole.project.json") })
        {
            File.ReadAllText(upgraded).Should().Contain("\"schemaVersion\":2").And.Contain("\"rebuildTested\":false");
            DocumentCaptureFile.Read(upgraded).Scope!.RebuildTested.Should().BeFalse();
        }

        // Below full it goes, from version 1 and from version 2, and the copy validates.
        foreach (var input in new[] { source, folder.In("streamed.project.json") })
        {
            var capture = DocumentCaptureFile.Read(input);
            var reduced = GeometryReduction.Reduce(File.ReadAllText(input), capture, GeometryLevel.Summary, out _);
            reduced.Should().NotContain("rebuildTested");
            DocumentCaptureFile.SaveText(reduced, folder.In("reduced.project.json"));
            File.ReadAllText(folder.In("reduced.project.json")).Should().NotContain("rebuildTested");
            DocumentCaptureValidator.ValidateFile(folder.In("reduced.project.json")).Should().BeEmpty();

            // At full it stays.
            GeometryReduction.Reduce(File.ReadAllText(input), capture, GeometryLevel.Full, out _).Should().Contain("rebuildTested");
        }
    }

    [Fact]
    public void A_slice_of_a_capture_with_untested_shapes_says_so()
    {
        using var folder = new Folder();
        var path = folder.In("untested.project.json");
        DocumentCaptureFile.Save(Untested(), path);

        using var source = CaptureFileSource.Open(path, folder.Path);
        using var slice = CaptureFetch.Fetch(source, [SampleCapture.WallId], new FetchOptions { Depth = 0 });
        slice.Envelope.Scope!.RebuildTested.Should().BeFalse("its shapes are the source's, untested");
        slice.Save(folder.In("slice.project.json"));
        File.ReadAllText(folder.In("slice.project.json")).Should().Contain("\"rebuildTested\":false");
        DocumentCaptureValidator.ValidateFile(folder.In("slice.project.json")).Should().BeEmpty();

        // A slice of a tested capture says nothing, as its source.
        using var tested = CaptureFetch.Fetch(CaptureSources.Of(SampleCapture.Populated()), [SampleCapture.WallId], new FetchOptions { Depth = 0 });
        tested.Envelope.Scope!.RebuildTested.Should().BeNull();
    }

    // ---- the optional reads ----

    [Fact]
    public void What_was_asked_for_is_in_the_file_in_its_slices_and_in_no_other_file()
    {
        using var folder = new Folder();
        var path = folder.In("asked.project.json");
        var capture = SampleCapture.Populated();
        capture.Scope!.RevitWarnings = true;
        capture.Scope.ScheduleCells = true;
        capture.Scope.AskedFor().Should().Equal("revitWarnings", "scheduleCells");
        DocumentCaptureFile.Save(capture, path);

        File.ReadAllText(path).Should().Contain("\"revitWarnings\":true").And.Contain("\"scheduleCells\":true").And.NotContain("viewElements");
        DocumentCaptureValidator.ValidateFile(path).Should().BeEmpty();
        DocumentCaptureComparer.Instance.Equals(DocumentCaptureFile.Read(path), capture).Should().BeTrue();
        using var source = CaptureFileSource.Open(path, folder.Path);
        using var slice = CaptureFetch.Fetch(source, [SampleCapture.WallId], new FetchOptions { Depth = 0 });
        slice.Envelope.Scope!.AskedFor().Should().Equal("revitWarnings", "scheduleCells");

        DocumentCaptureFile.Save(SampleCapture.Populated(), folder.In("plain.project.json"));
        File.ReadAllText(folder.In("plain.project.json")).Should().NotContain("revitWarnings").And.NotContain("scheduleCells");
    }

    [Fact]
    public void An_optional_read_is_true_or_absent()
    {
        Problems(c => c.Scope!.RevitWarnings = false).Should().Equal("scope.revitWarnings is false; it is true or absent.");
        Problems(c => c.Scope!.ViewElements = false).Should().Equal("scope.viewElements is false; it is true or absent.");
        Problems(c => c.Scope!.ElementOverrides = false).Should().Equal("scope.elementOverrides is false; it is true or absent.");
        Problems(c => c.Scope!.ScheduleCells = false).Should().Equal("scope.scheduleCells is false; it is true or absent.");
        Problems(c => c.Scope!.ScheduleCells = true).Should().BeEmpty();
    }

    /// <summary>A folder of its own, deleted after the test.</summary>
    private sealed class Folder : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sRvtTests", Guid.NewGuid().ToString("N"))).FullName;

        public string In(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // Best effort, as in StreamingCaptureTests.
            }
        }
    }
}
