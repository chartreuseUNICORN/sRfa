using System;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary>Shapes left out of a finished capture: the file must say so, and nothing else may change.</summary>
public class GeometryReductionTests
{
    private static DocumentCapture Reduced(GeometryLevel level, Action<DocumentCapture>? before = null)
    {
        var capture = SampleCapture.Populated();
        before?.Invoke(capture);
        var reduced = Reduced(CanonicalJson.Serialize(capture), level);
        DocumentCapture result = DocumentCaptureFile.Parse(reduced);
        DocumentCaptureValidator.Validate(result, reduced).Should().BeEmpty();
        CanonicalJson.Compact(Encoding.UTF8.GetBytes(CanonicalJson.Serialize(result))).Should()
            .Equal(CanonicalJson.Compact(Encoding.UTF8.GetBytes(reduced)), "canonical stays canonical");
        return result;
    }

    private static string Reduced(string json, GeometryLevel level) =>
        GeometryReduction.Reduce(json, DocumentCaptureFile.Parse(json), level, out _);

    [Fact]
    public void A_summary_keeps_keys_placements_boxes_and_measures()
    {
        var full = SampleCapture.Populated();

        var summary = Reduced(GeometryLevel.Summary);

        summary.Scope!.Geometry.Should().Be("summary");
        summary.Geometry.Keys.Should().Equal(full.Geometry.Keys);
        summary.Geometry.Values.Should().OnlyContain(s => s.IsSummaryOnly());
        summary.Geometry.Values.Single().Summary.Should().BeEquivalentTo(full.Geometry.Values.Single().Summary);

        var (was, now) = (full.Nodes[SampleCapture.WallId].Geometry!, summary.Nodes[SampleCapture.WallId].Geometry!);
        now.Box.Should().BeEquivalentTo(was.Box);
        now.Shapes.Single().PlacementHash.Should().Be(was.Shapes.Single().PlacementHash);
        now.Shapes.Single().FaceMaterials.Should().BeEmpty("the faces it listed are gone");
        summary.Warnings[0].Should().StartWith("geometry: reduced from 'full' to 'summary'");
        summary.Warnings.Skip(1).Should().Equal(full.Warnings);
    }

    [Fact]
    public void None_removes_shapes_and_placements_and_leaves_the_rest()
    {
        var none = Reduced(GeometryLevel.None);

        none.Scope!.Geometry.Should().Be("none");
        none.Geometry.Should().BeEmpty();
        none.Nodes.Values.Should().OnlyContain(n => n.Geometry == null);
        none.Nodes[SampleCapture.WallId].Members["Geometry"].Should().BeEquivalentTo(ValueNode.Denied(ValueReasons.GeometryLeftOut));

        none.Nodes[SampleCapture.WallId].Parameters[0].Spec.Should().Be("autodesk.spec.aec:length-2.0.0");

        // Put back what was taken away, and it is the capture it was.
        var full = SampleCapture.Populated();
        none.Geometry = full.Geometry;
        none.Nodes[SampleCapture.WallId].Geometry = full.Nodes[SampleCapture.WallId].Geometry;
        none.Nodes[SampleCapture.WallId].Members["Geometry"] = full.Nodes[SampleCapture.WallId].Members["Geometry"];
        none.Scope.Geometry = "full";
        none.Warnings.RemoveAt(0);
        none.Types = full.Types;
        CanonicalJson.Serialize(none).Should().Be(CanonicalJson.Serialize(full));
    }

    [Fact]
    public void A_shape_is_left_out_wherever_a_value_names_it()
    {
        static ValueNode Shape() => ValueNode.FromGeometry(SampleCapture.GeometryHash);

        var none = Reduced(GeometryLevel.None, c =>
        {
            var wall = c.Nodes[SampleCapture.WallId];
            wall.Members["L"] = ValueNode.FromList([Shape()], ordered: true);
            wall.Members["M"] = ValueNode.FromMap(new() { ["k"] = ValueNode.FromObject("Autodesk.Revit.DB.Wall", new() { ["S"] = Shape() }) });
            wall.Parameters[0].Value = Shape();
        });

        CanonicalJson.Serialize(none).Should().NotContain(SampleCapture.GeometryHash);
    }

    [Fact]
    public void Types_that_only_shapes_used_go_with_them()
    {
        var curve = new TypeDef();

        Reduced(GeometryLevel.None, c => c.Types!["Autodesk.Revit.DB.Line"] = curve).Types.Should()
            .NotContainKey("Autodesk.Revit.DB.Line").And.ContainKey("Autodesk.Revit.DB.Element", "bases stay");
    }

    [Fact]
    public void Geometry_is_never_added()
    {
        var summary = CanonicalJson.Serialize(Reduced(GeometryLevel.Summary));

        FluentActions.Invoking(() => Reduced(summary, GeometryLevel.Full)).Should().Throw<NotSupportedException>()
            .WithMessage("*holds geometry 'summary'*'full' cannot be made*");
    }

    [Theory]
    [InlineData(GeometryLevel.Full)]
    [InlineData(GeometryLevel.Summary)]
    [InlineData(GeometryLevel.None)]
    public void The_same_level_again_changes_nothing(GeometryLevel level)
    {
        var text = CanonicalJson.Serialize(Reduced(level));

        Reduced(text, level).Should().Be(text);
    }

    [Fact]
    public void A_shape_without_measures_cannot_become_a_summary()
    {
        var capture = SampleCapture.Populated();
        capture.Geometry.Values.Single().Summary = null;

        FluentActions.Invoking(() => Reduced(CanonicalJson.Serialize(capture), GeometryLevel.Summary)).Should()
            .Throw<NotSupportedException>().WithMessage("*has no summary*");
    }

    [Theory]
    [InlineData(GeometryLevel.Summary)]
    [InlineData(GeometryLevel.None)]
    public void Unknown_fields_stay_or_are_named_when_they_go_with_a_shape(GeometryLevel level)
    {
        var json = JsonNode.Parse(CanonicalJson.Serialize(SampleCapture.Populated()))!;
        var wall = json["nodes"]![SampleCapture.WallId]!;
        var kept = new[]
        {
            json, wall, wall["members"]!["Geometry"]!, wall["members"]!["Location"]!["members"]!["Level"]!, wall["members"]!["Layers"]!["items"]![0]!,
            wall["members"]!["Overrides"]!["entries"]!["OST_Walls"]!, wall["parameters"]![0]!, wall["parameters"]![0]!["value"]!,
            json["scope"]!, json["coverage"]!, json["types"]!["Autodesk.Revit.DB.Wall"]!
        };
        for (var i = 0; i < kept.Length; i++) kept[i]["later" + i] = JsonNode.Parse("{\"b\":1.50,\"a\":[1E3]}");
        wall["geometry"]!["ofNode"] = 1;
        wall["geometry"]!["shapes"]![0]!["ofPlacement"] = 1;
        json["geometry"]![SampleCapture.GeometryHash]!["ofShape"] = 1;

        var text = json.ToJsonString();
        var reduced = GeometryReduction.Reduce(text, DocumentCaptureFile.Parse(text), level, out var warnings);

        for (var i = 0; i < kept.Length; i++) reduced.Should().Contain($"\"later{i}\":{{\"b\":1.50,\"a\":[1E3]}}");
        reduced.Contains("\"ofNode\"").Should().Be(level == GeometryLevel.Summary);
        reduced.Contains("\"ofPlacement\"").Should().Be(level == GeometryLevel.Summary);
        reduced.Should().NotContain("\"ofShape\"");
        warnings.Should().HaveCount(2);
        warnings[1].Should().EndWith(level == GeometryLevel.Summary ? ": ofShape." : ": ofNode, ofPlacement, ofShape.");
        DocumentCaptureFile.Parse(reduced).Warnings.Take(2).Should().Equal(warnings);
    }

    [Fact]
    public void A_summary_orders_placements_without_the_materials_that_are_gone()
    {
        var summary = Reduced(GeometryLevel.Summary, c =>
        {
            var shapes = c.Nodes[SampleCapture.WallId].Geometry!.Shapes;
            var many = shapes[0];
            // Sorts before the other with its materials, and after it in no case without them.
            shapes.Insert(0, new PlacedShape
            {
                Shape = many.Shape, Placement = many.Placement, PlacementHash = many.PlacementHash,
                FaceMaterials = [BuiltInRefs.Category("OST_Doors")]
            });
        });

        summary.Nodes[SampleCapture.WallId].Geometry!.Shapes.Select(s => s.FaceMaterials!.Count).Should().Equal(0, 1);
    }

    [Fact]
    public void A_summary_keeps_the_stub_of_a_material_that_only_faces_named()
    {
        var summary = Reduced(GeometryLevel.Summary, c =>
        {
            c.Nodes["paint"] = new Node { Class = "Autodesk.Revit.DB.Material", Name = "Paint", Stub = true };
            c.Nodes[SampleCapture.WallId].Geometry!.Shapes[0].FaceMaterials![1] = "paint";
        });

        summary.Nodes["paint"].Stub.Should().BeTrue();
        CanonicalJson.Serialize(summary).Should().NotContain("\"paint\",").And.NotContain("\"ref\": \"paint\"");
    }

    [Fact]
    public void A_capture_without_a_scope_gains_one_that_says_what_is_assumed()
    {
        var none = Reduced(GeometryLevel.None, c => c.Scope = null);

        none.Scope.Should().BeEquivalentTo(new CaptureScope { AllElements = false, Geometry = "none" });
        none.Warnings[0].Should().StartWith("geometry: reduced from 'full'");
        none.Warnings[1].Should().StartWith("scope: not recorded by the capture");
    }
}
