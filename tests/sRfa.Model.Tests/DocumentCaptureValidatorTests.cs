using System;
using System.Collections.Generic;
using sRfa.Serialization;

namespace sRfa.Model.Tests;

/// <summary>
/// docs/PROJECT-CAPTURE-PLAN.md, step 2: a well-formed capture validates, and a hand-built one
/// with a dangling <c>ref</c> fails — wherever the ref is hidden.
/// </summary>
public class DocumentCaptureValidatorTests
{
    private const string Missing = "ffffffff-ffff-4fff-8fff-ffffffffffff-deadbeef";

    private static Node Wall(DocumentCapture c) => c.Nodes[SampleCapture.WallId];

    [Fact]
    public void A_well_formed_capture_has_no_problems()
    {
        var capture = SampleCapture.Populated();

        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
        DocumentCaptureValidator.Validate(capture, CanonicalJson.Serialize(capture)).Should().BeEmpty();
    }

    [Fact]
    public void An_empty_capture_is_valid()
    {
        DocumentCaptureValidator.Validate(new DocumentCapture()).Should().BeEmpty();
    }

    /// <summary>Negative control for the sample itself: its refs resolve only because the targets exist.</summary>
    [Fact]
    public void Removing_a_referenced_node_breaks_every_ref_to_it()
    {
        var capture = SampleCapture.Populated();
        capture.Nodes.Remove(SampleCapture.LevelId);

        DocumentCaptureValidator.Validate(capture).Should().BeEquivalentTo(
            $"nodes['{SampleCapture.WallId}'].members['Location'].members['Level'] refers to '{SampleCapture.LevelId}', which is neither a node nor a built-in.",
            $"nodes['{SampleCapture.WallId}'].members['Layers'].items[2] refers to '{SampleCapture.LevelId}', which is neither a node nor a built-in.");
    }

    [Fact]
    public void A_dangling_ref_in_a_nested_member_fails()
    {
        var capture = SampleCapture.Populated();
        Wall(capture).Members["Location"].Members!["Curve"] = ValueNode.FromObject("Autodesk.Revit.DB.Line",
            new Dictionary<string, ValueNode> { ["Owner"] = ValueNode.FromRef(Missing) });

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Be(
            $"nodes['{SampleCapture.WallId}'].members['Location'].members['Curve'].members['Owner'] refers to '{Missing}', which is neither a node nor a built-in.");
    }

    [Fact]
    public void A_dangling_ref_in_a_map_entry_fails()
    {
        var capture = SampleCapture.Populated();
        Wall(capture).Members["Overrides"].Entries!["Bad"] = ValueNode.FromRef(Missing);

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain(".entries['Bad']");
    }

    [Fact]
    public void A_dangling_ref_in_a_parameter_value_fails()
    {
        var capture = SampleCapture.Populated();
        Wall(capture).Parameters[1].Value = ValueNode.FromRef(Missing);

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Be(
            $"nodes['{SampleCapture.WallId}'].parameters[1].value refers to '{Missing}', which is neither a node nor a built-in.");
    }

    [Fact]
    public void A_dangling_geometry_hash_fails()
    {
        var capture = SampleCapture.Populated();
        capture.Geometry.Remove(SampleCapture.GeometryHash);

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Be(
            $"nodes['{SampleCapture.WallId}'].members['Geometry'] names geometry '{SampleCapture.GeometryHash}', which has no geometry entry.");
    }

    [Fact]
    public void An_unknown_kind_fails()
    {
        var capture = SampleCapture.Populated();
        capture.Kind = "family";

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain("kind is 'family'");
    }

    [Fact]
    public void A_missing_kind_fails()
    {
        var capture = SampleCapture.Populated();
        capture.Kind = null;

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain("kind is missing");
    }

    [Fact]
    public void An_unknown_schema_version_fails()
    {
        var capture = SampleCapture.Populated();
        capture.SchemaVersion = 2;

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Be(
            "schemaVersion is 2, expected 1.");
    }

    [Fact]
    public void A_local_kind_timestamp_fails()
    {
        var capture = SampleCapture.Populated();
        capture.CapturedUtc = DateTime.SpecifyKind(capture.CapturedUtc!.Value, DateTimeKind.Local);

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain("capturedUtc");
    }

    // ---- built-in refs ----

    [Theory]
    [InlineData("BuiltInCategory.OST_Walls")]
    [InlineData("BuiltInParameter.WALL_ATTR_WIDTH_PARAM")]
    [InlineData("BuiltInLinePattern.Solid")]
    [InlineData("BuiltInLinePattern.Id3000012")]
    public void A_built_in_ref_resolves_without_a_node(string target)
    {
        var capture = SampleCapture.Populated();
        Wall(capture).Members["Extra"] = ValueNode.FromRef(target);

        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
    }

    [Theory]
    [InlineData("BuiltInCategory.")]
    [InlineData("builtincategory.OST_Walls")]
    [InlineData("BuiltInFoo.Bar")]
    [InlineData("BuiltInLinePattern.Aligning Line")]
    [InlineData("BuiltInLinePattern.3000012")]
    [InlineData("BuiltInLinePattern.")]
    [InlineData("OST_Walls")]
    public void A_malformed_built_in_ref_is_dangling(string target)
    {
        var capture = SampleCapture.Populated();
        Wall(capture).Members["Extra"] = ValueNode.FromRef(target);

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain("neither a node nor a built-in");
    }

    [Fact]
    public void A_ref_with_no_target_fails()
    {
        var capture = SampleCapture.Populated();
        Wall(capture).Members["Extra"] = new ValueNode { Kind = ValueKinds.Ref };

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain("ref with no target");
    }

    [Fact]
    public void A_ref_inside_a_geometry_brep_is_checked_too()
    {
        var capture = SampleCapture.Populated();
        capture.Geometry[SampleCapture.GeometryHash].Brep!.Members!["Material"] = ValueNode.FromRef(Missing);

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().StartWith(
            $"geometry['{SampleCapture.GeometryHash}'].brep.members['Material']");
    }

    // ---- keys and parameter identity ----

    [Fact]
    public void Node_keys_differing_only_by_case_fail()
    {
        var capture = SampleCapture.Populated();
        capture.Nodes[SampleCapture.LevelId.ToUpperInvariant()] = new Node();

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain("differ only by case");
    }

    [Fact]
    public void A_repeated_parameter_identity_fails()
    {
        var capture = SampleCapture.Populated();
        Wall(capture).Parameters.Add(new ParameterEntry
        {
            Kind = ParameterKinds.Project,
            Key = "Fire Rating",
            StorageType = "String",
            Value = ValueNode.FromString("2 hr")
        });

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain(
            "has parameter project 'Fire Rating' more than once");
    }

    [Fact]
    public void The_same_key_under_different_parameter_kinds_is_allowed()
    {
        var capture = SampleCapture.Populated();
        Wall(capture).Parameters.Add(new ParameterEntry
        {
            Kind = ParameterKinds.Shared,
            Key = "Fire Rating",
            StorageType = "String",
            Value = ValueNode.FromString("2 hr")
        });

        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
    }

    [Fact]
    public void An_unknown_parameter_kind_and_a_missing_value_fail()
    {
        var capture = SampleCapture.Populated();
        Wall(capture).Parameters.Add(new ParameterEntry { Kind = "global", Key = "Spacing" });

        DocumentCaptureValidator.Validate(capture).Should().HaveCount(2)
            .And.Contain(p => p.Contains("has kind 'global'"))
            .And.Contain(p => p.Contains("has no value"));
    }

    /// <summary>
    /// A repeated JSON key never reaches the model — one value silently wins — so it can only be
    /// caught in the source text.
    /// </summary>
    [Fact]
    public void A_duplicate_node_key_in_the_source_json_fails()
    {
        var json = CanonicalJson.Serialize(SampleCapture.Populated());
        var levelEntry = $"\"{SampleCapture.LevelId}\": {{";
        json.Should().Contain(levelEntry);
        var duplicated = json.Replace(levelEntry,
            $"\"{SampleCapture.LevelId}\": {{ \"name\": \"twin\" }},\n    {levelEntry}");

        var capture = DocumentCaptureFile.Parse(duplicated);
        var problems = DocumentCaptureValidator.Validate(capture, duplicated);

        problems.Should().ContainSingle().Which.Should().Be(
            $"duplicate key '{SampleCapture.LevelId}' in $['nodes'].");
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty(
            "the model alone cannot see the duplicate, which is why the source text is checked");
    }

    // ---- stubs ----

    [Fact]
    public void A_stub_with_no_members_or_parameters_is_valid()
    {
        var capture = SampleCapture.Populated();

        capture.Nodes[SampleCapture.LevelId].Stub.Should().BeTrue("the sample's level is a stub");
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
    }

    [Fact]
    public void A_stub_with_members_fails()
    {
        var capture = SampleCapture.Populated();
        capture.Nodes[SampleCapture.LevelId].Members["Elevation"] = ValueNode.FromDouble(0);

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain("is a stub but has members or parameters");
    }

    [Fact]
    public void A_stub_with_parameters_fails()
    {
        var capture = SampleCapture.Populated();
        capture.Nodes[SampleCapture.LevelId].Parameters.Add(new ParameterEntry
        {
            Kind = ParameterKinds.BuiltIn,
            Key = "LEVEL_ELEV",
            StorageType = "Double",
            Value = ValueNode.FromDouble(0)
        });

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain("is a stub but has members or parameters");
    }

    [Fact]
    public void An_explicit_stub_false_fails()
    {
        var capture = SampleCapture.Populated();
        Wall(capture).Stub = false;

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain("has stub false");
    }

    [Fact]
    public void A_walked_node_omits_stub_and_a_stub_writes_true()
    {
        var json = CanonicalJson.Serialize(SampleCapture.Populated());

        json.Split(new[] { "\"stub\"" }, StringSplitOptions.None).Length.Should().Be(2, "only the level is a stub");
        json.Should().Contain("\"stub\": true");
    }
}
