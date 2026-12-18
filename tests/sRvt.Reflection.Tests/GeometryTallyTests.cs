using System.Collections.Generic;
using System.Linq;
using sRvt.Capture.Project;
using sRvt.Geometry;
using sRvt.Model.Tests;

namespace sRvt.Reflection.Tests;

/// <summary>Each way a capture can be wrong about geometry must show in what <see cref="GeometryCaptureCheck"/> decides by.</summary>
public class GeometryTallyTests
{
    private const string Key = "e-1";

    /// <summary>One cube and one mesh: seven faces that can have a material.</summary>
    private static DocumentCapture Capture(params string?[]? materials) => new()
    {
        Nodes =
        {
            [Key] = new Node
            {
                Geometry = new NodeGeometry { Shapes = { new PlacedShape { Shape = "s", FaceMaterials = materials?.ToList() } } }
            }
        },
        Geometry = { ["s"] = new GeometryBlob { Solids = { GeometrySamples.Cube(1) }, Meshes = { new MeshDef() } } }
    };

    private static RevitGeometry Revit(params string?[] materials)
    {
        var revit = new RevitGeometry { Solids = 1, Meshes = 1 };
        revit.Materials.AddRange(materials.Length == 0 ? new string?[7] : materials);
        return revit;
    }

    private static GeometryTally Tally(DocumentCapture capture, RevitGeometry revit, params string[] warnings)
    {
        capture.Warnings.AddRange(warnings);
        var tally = new GeometryTally(capture);
        tally.Add(Key, "Wall", revit);
        return tally;
    }

    private static int Faults(GeometryTally tally) =>
        new[] { tally.Failed, tally.Absent, tally.OnlyReported, tally.Unreported, tally.Extra, tally.OtherCounts, tally.OtherMaterials }.Sum(l => l.Count);

    [Fact]
    public void A_right_capture_has_no_fault()
    {
        Faults(Tally(Capture(null), Revit())).Should().Be(0);
        Faults(Tally(Capture("m"), Revit("m", "m", "m", "m", "m", "m", "m"))).Should().Be(0, "one entry stands for every face");
        Faults(Tally(Capture("m", null, null, "n", null, null, null), Revit("n", null, null, null, null, null, "m"))).Should().Be(0, "faces may be in another order");
        Faults(Tally(new DocumentCapture(), new RevitGeometry())).Should().Be(0);
        Tally(Capture(null), Revit()).Counts().Should().StartWith("1 elements with geometry, 1 captured, 0 only reported").And.EndWith("allowed: none");
    }

    [Theory]
    [InlineData(2, 1, 0)]
    [InlineData(1, 2, 0)]
    [InlineData(1, 1, 1)]
    [InlineData(0, 1, 0)]
    public void Another_number_of_solids_meshes_or_curves_is_a_fault(int solids, int meshes, int curves)
    {
        var revit = Revit();
        (revit.Solids, revit.Meshes, revit.Curves) = (solids, meshes, curves);

        Tally(Capture(null), revit).OtherCounts.Should().ContainSingle().Which.Should().Contain(Key);
    }

    [Fact]
    public void A_material_that_the_capture_lacks_or_adds_is_a_fault()
    {
        Tally(Capture(null), Revit("m", null, null, null, null, null, null)).OtherMaterials.Should().ContainSingle();
        Tally(Capture("m"), Revit()).OtherMaterials.Should().ContainSingle();
        Tally(Capture("m"), Revit("m", "m", "m", "m", "m", "m", null)).OtherMaterials.Should().ContainSingle();
    }

    [Fact]
    public void An_element_the_capture_lacks_is_a_fault_whether_or_not_a_warning_names_it()
    {
        var reported = Tally(new DocumentCapture(), Revit(), $"node {Key}: geometry: It broke.", "node other: geometry: x");
        reported.OnlyReported.Should().Equal($"Wall {Key}: It broke.");
        reported.Unreported.Should().BeEmpty();

        Tally(new DocumentCapture(), Revit(), "node other: geometry: x").Unreported.Should().Equal($"Wall {Key}");
        Tally(Capture(null), new RevitGeometry()).Extra.Should().Equal($"Wall {Key}");
        Tally(Capture(null), new RevitGeometry { Failure = "E" }).OtherCounts.Should().ContainSingle();
    }

    [Fact]
    public void Failed_elements_and_geometry_reported_missing_are_faults()
    {
        Tally(Capture(null), Revit(), $"node x: geometry: {GeometryTable.Failed}E.", $"geometry: an element whose UniqueId cannot be read: {GeometryTable.Failed}E.")
            .Failed.Should().HaveCount(2);
        Tally(Capture(null), Revit(), $"node x: geometry: A Solid {ReadProblems.Missing}: E", $"node x: geometry: {ReadProblems.NoTriangles}: E")
            .Absent.Should().HaveCount(2);
    }

    /// <summary>The one difference that is right. It has to be reported by the capture as well.</summary>
    [Fact]
    public void Materials_of_another_document_are_allowed_by_name_when_the_capture_says_so()
    {
        var revit = Revit();
        revit.OthersMaterials = 7;

        var told = Tally(Capture(null), revit, $"node {Key}: geometry: {ReadProblems.OthersMaterials}");
        Faults(told).Should().Be(0);
        told.Allowed.Values.Should().Equal(1);
        told.Counts().Should().EndWith("allowed: 1 materials left out because the geometry belongs to another document");

        Tally(Capture(null), revit).OtherMaterials.Should().ContainSingle();
    }
}
