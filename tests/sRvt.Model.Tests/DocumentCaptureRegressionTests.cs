using System;
using System.IO;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary>
/// Regressions from the step 2 verifier pass, one region per finding. Each test failed against
/// 7a12b21 (the original step 2 commit).
/// </summary>
public class DocumentCaptureRegressionTests
{
    private static readonly DocumentCaptureComparer Comparer = DocumentCaptureComparer.Instance;

    // ---- B1: duplicate keys under the deserializer's case-insensitive property binding ----

    /// <summary>
    /// "nodes" and "Nodes" both bind to <see cref="DocumentCapture.Nodes"/>; one copy is silently
    /// dropped, and with it the dangling ref it carried. The validator reports it, and a reader refuses it.
    /// </summary>
    [Fact]
    public void Envelope_properties_differing_only_by_case_are_duplicates()
    {
        const string json =
            "{\"kind\":\"project\",\"schemaVersion\":1," +
            "\"nodes\":{\"a\":{\"members\":{\"m\":{\"kind\":\"ref\",\"ref\":\"zzz\"}}}}," +
            "\"Nodes\":{\"b\":{}}}";

        var problems = DocumentCaptureValidator.ValidateText(json);

        // In the words of the readers that refuse it.
        problems.Should().ContainSingle().Which.Should().StartWith("The top-level name 'Nodes' is 'nodes' in another case");
        FluentActions.Invoking(() => DocumentCaptureFile.Parse(json)).Should().Throw<JsonException>()
            .WithMessage("The top-level name 'Nodes' is 'nodes' in another case*");
    }

    [Fact]
    public void Value_node_slots_differing_only_by_case_are_duplicates()
    {
        const string json =
            "{\"kind\":\"project\",\"schemaVersion\":1," +
            "\"nodes\":{\"a\":{\"members\":{\"m\":{\"kind\":\"ref\",\"ref\":\"zzz\",\"Ref\":\"a\"}}}}}";

        var problems = DocumentCaptureValidator.Validate(DocumentCaptureFile.Parse(json), json);

        problems.Should().ContainSingle().Which.Should().Be(
            "duplicate key 'Ref' in $['nodes']['a']['members']['m'].");
    }

    /// <summary>Dictionary keys stay ordinal: two members differing only by case are two members.</summary>
    [Fact]
    public void Member_names_differing_only_by_case_are_not_duplicates()
    {
        const string json =
            "{\"kind\":\"project\",\"schemaVersion\":1," +
            "\"nodes\":{\"a\":{\"members\":{\"m\":{\"kind\":\"int\",\"asInteger\":1},\"M\":{\"kind\":\"int\",\"asInteger\":2}}}}}";

        var capture = DocumentCaptureFile.Parse(json);

        capture.Nodes["a"].Members.Should().HaveCount(2);
        DocumentCaptureValidator.Validate(capture, json).Should().BeEmpty();
    }

    [Fact]
    public void A_kind_repeated_under_case_folding_is_refused_in_the_words_of_the_rule_of_top_level_names()
    {
        // Beside kind written as it is, a project capture's readers refuse it and its validators report it.
        const string Project = "{\"Kind\":\"family\",\"kind\":\"project\",\"schemaVersion\":1}";
        DocumentCaptureFile.DetectKind(Project).Should().Be("project");
        FluentActions.Invoking(() => DocumentCaptureFile.Parse(Project)).Should().Throw<JsonException>()
            .WithMessage("The top-level name 'Kind' is 'kind' in another case*");
        DocumentCaptureValidator.ValidateText(Project, out _).Should().Contain(p => p.StartsWith("The top-level name 'Kind' is 'kind' in another case"));

        // Any other document is refused by detection, in the same words.
        var act = () => DocumentCaptureFile.DetectKind("{\"Kind\":\"project\",\"kind\":\"family\"}");
        act.Should().Throw<JsonException>().WithMessage("The top-level name 'Kind' is 'kind' in another case*");
    }

    // ---- N1: built-in member must be an identifier ----

    [Theory]
    [InlineData("BuiltInCategory. ")]
    [InlineData("BuiltInCategory.\n")]
    [InlineData("BuiltInCategory.1OST")]
    [InlineData("BuiltInParameter.WALL ATTR")]
    [InlineData("BuiltInParameter.WALL-ATTR")]
    public void A_built_in_member_that_is_not_an_identifier_is_rejected(string target)
    {
        BuiltInRefs.IsBuiltIn(target).Should().BeFalse();
    }

    [Theory]
    [InlineData("BuiltInCategory.OST_Walls")]
    [InlineData("BuiltInParameter._X1")]
    public void A_built_in_identifier_member_is_accepted(string target)
    {
        BuiltInRefs.IsBuiltIn(target).Should().BeTrue();
    }

    // ---- G1: -0.0 and 0.0 write the same bytes, so the comparer folds them ----

    [Fact]
    public void Negative_zero_round_trips_as_equal()
    {
        var original = SampleCapture.Populated();
        original.Geometry[SampleCapture.GeometryHash].Summary!.Volume = -0.0;
        original.Geometry[SampleCapture.GeometryHash].Summary!.Centroid!.X = -0.0;
        original.Nodes[SampleCapture.WallId].Members["Width"].AsDouble = -0.0;

        var restored = CanonicalJson.Deserialize<DocumentCapture>(CanonicalJson.Serialize(original));

        Comparer.Equals(original, restored).Should().BeTrue();
    }

    // ---- G2: non-finite geometry doubles ----

    [Fact]
    public void Non_finite_geometry_doubles_serialize_as_strings_and_round_trip()
    {
        var original = SampleCapture.Populated();
        var summary = original.Geometry[SampleCapture.GeometryHash].Summary!;
        summary.Volume = double.NaN;
        summary.SurfaceArea = double.PositiveInfinity;
        summary.Centroid!.Z = double.NegativeInfinity;

        var json = CanonicalJson.Serialize(original);

        json.Should().Contain("\"volume\": \"NaN\"")
            .And.Contain("\"surfaceArea\": \"Infinity\"")
            .And.Contain("\"z\": \"-Infinity\"");
        var restored = CanonicalJson.Deserialize<DocumentCapture>(json);
        Comparer.Equals(original, restored).Should().BeTrue();
        CanonicalJson.Serialize(restored).Should().Be(json);
    }

    [Fact]
    public void A_non_numeric_string_in_a_geometry_double_is_rejected()
    {
        const string json = "{\"geometry\":{\"h\":{\"summary\":{\"volume\":\"lots\"}}}}";

        var act = () => DocumentCaptureFile.Parse(json);

        act.Should().Throw<JsonException>();
    }

    /// <summary>The family format's non-finite behaviour is pinned unchanged: it still refuses to write.</summary>
    [Fact]
    public void Family_serialization_of_a_non_finite_double_is_unchanged()
    {
        var family = SampleFamily.Populated();
        family.Types[0].Values["Width"].AsDouble = double.NaN;

        var act = () => CanonicalJson.Serialize(family);

        act.Should().Throw<Exception>();
    }

    // ---- N3: the mutation map's type set is derived, not hand-written ----

    [Fact]
    public void The_envelope_type_set_is_discovered_from_DocumentCapture()
    {
        SampleCapture.ModelTypes.Should().BeEquivalentTo(new[]
        {
            typeof(DocumentCapture), typeof(Node), typeof(ParameterEntry), typeof(ValueNode),
            typeof(GeometryBlob), typeof(GeometrySummary), typeof(PointDef), typeof(SatBlob),
            typeof(NodeGeometry), typeof(TransformDef), typeof(BoxDef), typeof(BRepDef), typeof(EdgeDef), typeof(FaceDef),
            typeof(LoopDef), typeof(CoEdgeDef), typeof(MeshDef), typeof(PrimitiveDef), typeof(PlacedShape),
            typeof(TypeDef), typeof(CaptureCoverage), typeof(ClassCoverage), typeof(NotCapturedArea),
            typeof(CaptureScope), typeof(ScopeSelection), typeof(FetchRecord)
        });
    }
}
