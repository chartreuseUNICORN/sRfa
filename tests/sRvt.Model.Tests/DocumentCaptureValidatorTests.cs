using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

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

        DocumentCaptureValidator.Validate(capture).Should().BeEquivalentTo(
            $"nodes['{SampleCapture.WallId}'].members['Geometry'] names geometry '{SampleCapture.GeometryHash}', which has no geometry entry.",
            $"nodes['{SampleCapture.WallId}'].geometry.shapes[0] names shape '{SampleCapture.GeometryHash}', which has no geometry entry.");
    }

    /// <summary>The face materials it names are in no list of a family capture, which is not a problem.</summary>
    [Fact]
    public void Family_geometry_is_valid_with_or_without_a_table()
    {
        var family = SampleFamily.Populated();
        family.Elements[0].Geometry!.Shapes[0].FaceMaterials![0] = Missing;
        DocumentCaptureValidator.ValidateGeometry(family).Should().BeEmpty();

        DocumentCaptureValidator.ValidateGeometry(new FamilyReference()).Should().BeEmpty();
    }

    [Fact]
    public void Family_geometry_gets_the_checks_of_a_project_capture()
    {
        var family = SampleFamily.Populated();
        var where = $"elements['{family.Elements[0].UniqueId}'].geometry.shapes[0]";
        family.Geometry!.Clear();
        DocumentCaptureValidator.ValidateGeometry(family).Should().Equal(
            $"{where} names shape '{SampleCapture.GeometryHash}', which has no geometry entry.");

        family.Geometry = null;
        DocumentCaptureValidator.ValidateGeometry(family).Should().ContainSingle("placements without a table dangle too");

        family = SampleFamily.Populated();
        family.Elements[0].Geometry!.Shapes[0].PlacementHash = "different";
        family.Geometry!["null"] = null!;
        family.Geometry[SampleCapture.GeometryHash].Meshes.Clear();
        var problems = DocumentCaptureValidator.ValidateGeometry(family);
        problems.Should().Contain(p => p.StartsWith(where) && p.Contains("different"))
            .And.Contain("geometry['null'] is null.")
            .And.Contain(p => p.StartsWith($"geometry['{SampleCapture.GeometryHash}']"), "its key is recomputed");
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
        capture.SchemaVersion = 3;

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Be(
            "schemaVersion is 3, expected 2.");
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

    // ---- geometry ----

    private static GeometryBlob Blob(DocumentCapture c) => c.Geometry[SampleCapture.GeometryHash];

    private static FaceDef Face(DocumentCapture c) => Blob(c).Solids[0].Faces[0];

    private static FaceDef Surfaced(DocumentCapture c) => Blob(c).Solids[0].Faces.First(f => f.Surface is not null);

    private static PlacedShape Placed(DocumentCapture c) => Wall(c).Geometry!.Shapes[0];

    private static void Extra(DocumentCapture c, ValueNode value) => Blob(c).Solids[0].Edges[0].Curve!.Members["Extra"] = value;

    private static void UseThrice(BRepDef brep)
    {
        var loop = brep.Faces[0].Loops[0];
        loop.CoEdges = [GeometrySamples.Use(0), GeometrySamples.Use(0), GeometrySamples.Use(0)];
        foreach (var other in brep.Faces.Skip(1).SelectMany(f => f.Loops).SelectMany(l => l.CoEdges).Where(e => e.EdgeId == 0))
            other.EdgeId = 1;
    }

    /// <summary>Each case is one mistake, and the one problem it must produce.</summary>
    public static IReadOnlyDictionary<string, Action<DocumentCapture>> GeometryMistakes { get; } =
        new Dictionary<string, Action<DocumentCapture>>
        {
            [".geometry.shapes[0] has placementHash 'different', but its placement hashes to"] = c => Placed(c).PlacementHash = "different",
            [".geometry.shapes[0] has placementHash '', but its placement hashes to"] = c => Placed(c).PlacementHash = null,
            [".geometry.shapes[0] has no placement"] = c => Placed(c).Placement = null,
            [".geometry.shapes[0] names no shape"] = c => Placed(c).Shape = null,
            [".geometry.shapes[1] is null"] = c => Wall(c).Geometry!.Shapes.Add(null!),
            [".geometry.box has no min"] = c => Wall(c).Geometry!.Box!.Min = null,
            [".geometry.box has no max"] = c => Wall(c).Geometry!.Box!.Max = null,
            ["is a stub but has geometry"] = c => c.Nodes[SampleCapture.LevelId].Geometry = new NodeGeometry(),
            ["holds a shape that hashes to"] = c =>
                GeometrySamples.At(Blob(c).Primitives[0], "GetEndPoint", "1", "X").AsDouble += 1e-6,
            [".geometry.shapes[0].faceMaterials[2] refers to"] = c => Placed(c).FaceMaterials![2] = Missing,
            [".geometry.shapes[0] has 6 faceMaterials, but its shape has 7 faces and meshes"] = c => Placed(c).FaceMaterials!.RemoveAt(6),
            [".geometry.shapes[0] has 0 faceMaterials"] = c => Placed(c).FaceMaterials!.Clear(),
            [".solids[0].faces[0].loops[0].coEdges[0] uses edge 99"] = c => Face(c).Loops[0].CoEdges[0].EdgeId = 99,
            [".solids[0].edges[1] repeats edge id 0"] = c => Repeat(Blob(c).Solids[0]),
            [".solids[0] has unknown kind 'Void'"] = c => Blob(c).Solids[0].Kind = "Void",
            [".surface has no type"] = c => Surfaced(c).Surface!.Type = null,
            [" has neither a surface nor a mesh"] = c => Surfaced(c).Surface = null,
            [" has both a surface and a mesh"] = c => Surfaced(c).Mesh = GeometrySamples.Triangle(),
            [".solids[0].edges[0].curve is missing"] = c => Blob(c).Solids[0].Edges[0].Curve = null,
            [".solids[0].edges[0].curve has no type"] = c => Blob(c).Solids[0].Edges[0].Curve!.Type = "",
            [".solids[0].edges[0].curve.members is null"] = c => Blob(c).Solids[0].Edges[0].Curve!.Members = null!,
            [".members['Extra'] has unknown kind 'Spiral'"] = c => Extra(c, new ValueNode { Kind = "Spiral" }),
            [".members['Extra'] has kind 'int' but no value"] = c => Extra(c, new ValueNode { Kind = ValueKinds.Int, AsDouble = 1 }),
            [".members['Extra'].items[1] is null"] = c =>
                Extra(c, ValueNode.FromList([ValueNode.Null(), null!], ordered: true)),
            [".members['Extra'] refers to"] = c => Extra(c, ValueNode.FromRef(Missing)),
            [".solids[0] uses edge 0 3 times; an edge has at most two uses"] = c => UseThrice(Blob(c).Solids[0]),
            [".solids[0] is a void but its kind is 'OpenShell'"] = c => (Blob(c).Solids[0].Kind, Blob(c).Solids[0].IsVoid) = (BRepKinds.OpenShell, true),
            [".solids[0].buildOrder does not name each of the 6 faces once"] = c => Blob(c).Solids[0].BuildOrder![0] = 0,
            [".solids[0].fallback.triangles[1] is 3, but there are 3 vertices"] = c => Blob(c).Solids[0].Fallback!.Triangles[1] = 3,
            [".meshes[0].triangles[0] is -1"] = c => Blob(c).Meshes[0].Triangles[0] = -1,
            [".meshes[0].triangles has 2 indices"] = c => Blob(c).Meshes[0].Triangles.RemoveAt(2),
            [".solids[1] is null"] = c => Blob(c).Solids.Add(null!),
            [".meshes is null"] = c => Blob(c).Meshes = null!,
            [".primitives[1] is null"] = c => Blob(c).Primitives.Add(null!)
        };

    /// <summary>Moves every use of edge 1 to edge 0 as well, so the repeated id is the only mistake.</summary>
    private static void Repeat(BRepDef brep)
    {
        brep.Edges[1].Id = 0;
        foreach (var coEdge in brep.Faces.SelectMany(f => f.Loops).SelectMany(l => l.CoEdges).Where(c => c.EdgeId == 1))
            coEdge.EdgeId = 0;
    }

    public static TheoryData<string> GeometryProblems
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var problem in GeometryMistakes.Keys)
                data.Add(problem);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(GeometryProblems))]
    public void A_geometry_mistake_is_one_problem(string problem)
    {
        var capture = SampleCapture.Populated();
        GeometryMistakes[problem](capture);

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain(problem);
    }

    [Fact]
    public void A_blob_under_the_wrong_key_fails()
    {
        var capture = new DocumentCapture { Geometry = { ["h"] = new GeometryBlob { Solids = { GeometrySamples.Cube() } } } };

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().StartWith(
            "geometry['h'] holds a shape that hashes to '");
    }

    [Fact]
    public void A_blob_with_no_shape_may_have_any_key()
    {
        var capture = new DocumentCapture { Geometry = { ["h"] = new GeometryBlob { Summary = new GeometrySummary() } } };

        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
    }

    [Fact]
    public void A_node_may_have_a_box_and_no_shape()
    {
        var capture = SampleCapture.Populated();
        Wall(capture).Geometry!.Shapes.Clear();

        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
    }

    /// <summary>The rule "a fallback mesh only on a whole B-rep" is held by the types, so there is nothing to validate.</summary>
    [Fact]
    public void Only_a_brep_can_carry_a_fallback()
    {
        SampleCapture.ModelTypes.Where(t => t.GetProperty("Fallback") is not null).Should().Equal(typeof(BRepDef));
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

    [Theory]
    [InlineData("", "Double")]
    [InlineData(@"C:\Users\someone\secret.rvt", "Double")]
    [InlineData("autodesk.spec.aec:length-2.0.0", "String")]
    public void A_spec_that_is_no_id_or_not_of_a_double_fails(string spec, string storage)
    {
        var capture = SampleCapture.Populated();
        (Wall(capture).Parameters[0].Spec, Wall(capture).Parameters[0].StorageType) = (spec, storage);

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain("only a Double has a spec");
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
    /// caught in the source text, where the checks of the text refuse it for every reader.
    /// </summary>
    [Fact]
    public void A_duplicate_node_key_in_the_source_json_fails()
    {
        var json = CanonicalJson.Serialize(SampleCapture.Populated());
        var levelEntry = $"\"{SampleCapture.LevelId}\": {{";
        json.Should().Contain(levelEntry);
        var duplicated = json.Replace(levelEntry,
            $"\"{SampleCapture.LevelId}\": {{ \"name\": \"twin\" }},\n    {levelEntry}");

        var message = $"*gives the key '{SampleCapture.LevelId}' twice in $['nodes']*";
        FluentActions.Invoking(() => DocumentCaptureFile.Parse(duplicated)).Should().Throw<System.Text.Json.JsonException>().WithMessage(message);
        FluentActions.Invoking(() => DocumentCaptureValidator.ValidateText(duplicated)).Should().Throw<System.Text.Json.JsonException>().WithMessage(message);
        FluentActions.Invoking(() => DocumentCaptureValidator.Validate(SampleCapture.Populated(), duplicated))
            .Should().Throw<System.Text.Json.JsonException>().WithMessage(message);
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

        json.Split(new[] { "\"stub\": true" }, StringSplitOptions.None).Length.Should().Be(2, "only the level is a stub");
        json.Should().NotContain("\"stub\": false");
    }

    // ---- version 2's encoding ----

    private static readonly string V2Fixture = Path.Combine(AppContext.BaseDirectory, "TestData", "ProjectCapture", "Versions", "v2.capture.json");

    /// <summary>The lenient parse that ValidateFile falls back to, which is internal.</summary>
    private static DocumentCapture ParseForValidation(string text) =>
        (DocumentCapture)typeof(DocumentCaptureFile).GetMethod("ParseForValidation", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [text])!;

    /// <summary>What the file reader, an entry at a time, and the whole-text reader report for one text, which must agree.</summary>
    private static List<string> ProblemsOfText(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".project.json");
        try
        {
            File.WriteAllText(path, text);
            var whole = DocumentCaptureValidator.Validate(ParseForValidation(text), text);
            DocumentCaptureValidator.TryValidateFile(path, out var streamed).Should().BeTrue();
            streamed.Should().Equal(whole);
            return whole;
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string V2(string from, string to)
    {
        var text = File.ReadAllText(V2Fixture).Replace("\r\n", "\n");
        text.Should().Contain(from);
        return text.Replace(from, to);
    }

    [Fact]
    public void A_bare_value_that_does_not_fit_its_shape_is_reported()
    {
        ProblemsOfText(V2("\"LevelId\":\"11111111-2222-4333-8444-555555555555-00000002\"", "\"LevelId\":7")).Should().ContainSingle()
            .Which.Should().Be("tables['Autodesk.Revit.DB.Wall']['11111111-2222-4333-8444-555555555555-00000001'].members['LevelId'] is a bare number, which does not fit its shape 'ref'.");
    }

    [Fact]
    public void A_bare_value_where_no_shape_is_declared_is_reported()
    {
        ProblemsOfText(V2("\"Location\":{\"kind\":\"denied\",\"reason\":\"disabled\"}", "\"Location\":\"here\"")).Should().ContainSingle()
            .Which.Should().Be("tables['Autodesk.Revit.DB.Wall']['11111111-2222-4333-8444-555555555555-00000001'].members['Location'] is a bare string, but no shape is declared there.");
    }

    [Fact]
    public void A_declaration_that_is_not_a_shape_is_reported()
    {
        ProblemsOfText(V2("{\"Geometry\":\"geometry\",\"LevelId\":\"ref\"}", "{\"Geometry\":\"geometry\",\"LevelId\":\"ref\",\"Other\":\"number\"}"))
            .Should().Contain(p => p.StartsWith("declarations.types['Autodesk.Revit.DB.Wall']['Other']", StringComparison.Ordinal));
    }

    [Fact]
    public void A_compact_parameter_without_a_definition_is_reported()
    {
        ProblemsOfText(V2("[[\"WALL_USER_HEIGHT_PARAM\",", "[[\"OTHER_PARAM\",")).Should()
            .Contain(p => p.Contains("names 'OTHER_PARAM', which has no definition in declarations.parameters.", StringComparison.Ordinal));
    }

    [Fact]
    public void A_json_null_value_is_reported()
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "ProjectCapture", "Versions", "v1.capture.json"))
            .Replace("\r\n", "\n");
        var at = text.IndexOf("\"Location\": {", StringComparison.Ordinal);
        at.Should().BePositive();
        var end = text.IndexOf('}', at);
        text = text.Substring(0, at) + "\"Location\": null" + text.Substring(end + 1);

        DocumentCaptureValidator.Validate(ParseForValidation(text), text).Should()
            .Contain("nodes['11111111-2222-4333-8444-555555555555-00000001'].members['Location'] is null; every value is an object with a kind.");
    }
}
