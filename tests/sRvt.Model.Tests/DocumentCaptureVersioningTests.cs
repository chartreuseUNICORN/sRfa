using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary>
/// The project-capture compatibility rules. docs/FORMAT.md cites these tests by name, so renaming
/// one means editing it.
/// </summary>
public class DocumentCaptureVersioningTests
{
    private const int Current = SchemaVersions.DocumentCaptureCurrent;
    private const string FrozenWall = "11111111-2222-4333-8444-555555555555-00000001";

    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "TestData", "ProjectCapture");

    // ---- older and current versions stay readable ----

    [Fact]
    public void The_small_fixture_reads()
    {
        // small.capture.json is the sample as this library serializes it, so it has the current number; the frozen
        // files under Versions keep the older ones.
        var path = Path.Combine(Fixtures, "small.capture.json");
        DocumentCaptureUpgrader.ReadDeclaredVersion(File.ReadAllText(path)).Should().Be(Current);

        var capture = DocumentCaptureFile.Read(path);

        capture.Nodes.Should().NotBeEmpty();
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
    }

    public static TheoryData<int> EveryVersion
    {
        get
        {
            var data = new TheoryData<int>();
            for (var version = 1; version <= Current; version++) data.Add(version);
            return data;
        }
    }

    /// <summary>Covers a schema bump by itself: it fails until the step and the new fixture exist.</summary>
    [Theory]
    [MemberData(nameof(EveryVersion))]
    public void Every_version_up_to_current_has_a_frozen_fixture_that_reads_and_validates(int version)
    {
        var path = Path.Combine(Fixtures, "Versions", $"v{version}.capture.json");
        DocumentCaptureUpgrader.ReadDeclaredVersion(File.ReadAllText(path)).Should().Be(version);

        var capture = DocumentCaptureFile.Read(path);

        capture.SchemaVersion.Should().Be(Current);
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
    }

    /// <summary>Solids, meshes, primitives and placements, which v1 gained without a new number: older files lack them.</summary>
    [Fact]
    public void The_frozen_v1_geometry_fixture_reads_validates_and_is_written_back_as_v2()
    {
        var text = File.ReadAllText(Path.Combine(Fixtures, "Versions", "v1-geometry.capture.json")).Replace("\r\n", "\n");

        var capture = DocumentCaptureFile.Parse(text);

        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
        capture.Geometry.Values.Should().Contain(shape => shape.Solids.Count > 0);
        capture.Nodes.Values.Should().Contain(node => node.Geometry != null);
        CanonicalJson.Serialize(capture).Should().Be(AsCurrent(text));
    }

    /// <summary>Enum type names, the type table and the coverage, which v1 gained without a new number too.</summary>
    [Fact]
    public void The_frozen_v1_types_and_coverage_fixture_reads_validates_and_is_written_back_as_v2()
    {
        var text = File.ReadAllText(Path.Combine(Fixtures, "Versions", "v1-types-coverage.capture.json")).Replace("\r\n", "\n");

        var capture = DocumentCaptureFile.Parse(text);

        DocumentCaptureValidator.Validate(capture, text).Should().BeEmpty();
        capture.Types!["Autodesk.Revit.DB.WallKind"].Values!["Basic"].Should().Be(0);
        capture.Types["Autodesk.Revit.DB.WallType"].Base.Should().Be("Autodesk.Revit.DB.ElementType");
        capture.Coverage!.Classes["Autodesk.Revit.DB.Wall"].OutOfScope().Should().Be(5);
        capture.Coverage.NotCaptured.Should().ContainSingle();
        CanonicalJson.Serialize(capture).Should().Be(AsCurrent(text));
    }

    /// <summary>The scope, and shapes of which there is only a summary, which v1 gained without a new number too.</summary>
    [Fact]
    public void The_frozen_v1_scope_fixture_reads_validates_and_is_written_back_as_v2()
    {
        var text = File.ReadAllText(Path.Combine(Fixtures, "Versions", "v1-scope.capture.json")).Replace("\r\n", "\n");

        var capture = DocumentCaptureFile.Parse(text);

        DocumentCaptureValidator.Validate(capture, text).Should().BeEmpty();
        capture.Scope!.AllElements.Should().BeTrue();
        capture.Scope.Geometry.Should().Be(GeometryLevels.Summary);
        capture.Scope.Selection!.Classes.Should().Equal("Wall");
        capture.Scope.Selection.Views.Should().BeNull();
        capture.Geometry.Should().ContainSingle().Which.Value.IsSummaryOnly().Should().BeTrue();
        CanonicalJson.Serialize(capture).Should().Be(AsCurrent(text));
    }

    /// <summary>Upgrading a v1 fixture gives its v2 twin, and writing a v2 file again gives the same bytes.</summary>
    [Theory]
    [InlineData("v1.capture.json", "v2.capture.json")]
    [InlineData("v1-geometry.capture.json", "v2-geometry.capture.json")]
    public void Writing_a_v1_fixture_gives_its_v2_twin_and_a_v2_file_itself(string v1, string v2)
    {
        var twin = File.ReadAllBytes(Path.Combine(Fixtures, "Versions", v2));
        var output = Path.Combine(Path.GetTempPath(), "srvt-v2-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            foreach (var source in new[] { v1, v2 })
            {
                var path = Path.Combine(Fixtures, "Versions", source);
                DocumentCaptureFile.SaveFile(path, output);
                File.ReadAllBytes(output).Should().Equal(twin, source + " through SaveFile");
                DocumentCaptureFile.SaveText(File.ReadAllText(path), output);
                File.ReadAllBytes(output).Should().Equal(twin, source + " through SaveText");
                // Not through the model: it writes the empty lists that these older files leave out.
            }
        }
        finally
        {
            File.Delete(output);
        }
    }

    /// <summary>Version 2 writes the same content another way: a v1 fixture and its v2 twin are one model.</summary>
    [Theory]
    [InlineData("v1.capture.json", "v2.capture.json")]
    [InlineData("v1-geometry.capture.json", "v2-geometry.capture.json")]
    public void A_v1_fixture_and_its_v2_twin_load_to_the_same_model(string v1, string v2)
    {
        var path = Path.Combine(Fixtures, "Versions", v2);
        var text = File.ReadAllText(path);

        var before = DocumentCaptureFile.Read(Path.Combine(Fixtures, "Versions", v1));
        var after = DocumentCaptureFile.Read(path);

        CanonicalJson.Serialize(after).Should().Be(CanonicalJson.Serialize(before));
        DocumentCaptureValidator.Validate(DocumentCaptureFile.Parse(text), text).Should().BeEmpty();
        DocumentCaptureValidator.TryValidateFile(path, out var problems).Should().BeTrue("a file this library writes is read an entry at a time");
        problems.Should().BeEmpty();
    }

    [Theory]
    [InlineData("v1.capture.json")]
    [InlineData("v1-geometry.capture.json")]
    [InlineData("v1-types-coverage.capture.json")]
    public void A_file_without_a_scope_has_null_for_it_and_does_not_gain_one(string fixture)
    {
        var capture = DocumentCaptureFile.Read(Path.Combine(Fixtures, "Versions", fixture));

        capture.Scope.Should().BeNull("absent means not recorded");
        CanonicalJson.Serialize(capture).Should().NotContain("\"scope\"");
    }

    /// <summary>The spec of a parameter, which v1 gained without a new number too.</summary>
    [Fact]
    public void The_frozen_v1_spec_fixture_reads_validates_and_is_written_back_as_v2()
    {
        var text = File.ReadAllText(Path.Combine(Fixtures, "Versions", "v1-spec.capture.json")).Replace("\r\n", "\n");

        var capture = DocumentCaptureFile.Parse(text);

        DocumentCaptureValidator.Validate(capture, text).Should().BeEmpty();
        capture.Nodes.Values.SelectMany(n => n.Parameters).Should().ContainSingle().Which.Spec.Should().Be("autodesk.spec.aec:length-2.0.0");
        CanonicalJson.Serialize(capture).Should().Be(AsCurrent(text));
    }

    [Fact]
    public void A_file_without_specs_has_null_for_them_and_is_the_same_content_as_one_with_them()
    {
        var before = DocumentCaptureFile.Read(Path.Combine(Fixtures, "Versions", "v1.capture.json"));
        var after = DocumentCaptureFile.Read(Path.Combine(Fixtures, "Versions", "v1-spec.capture.json"));

        before.Nodes.Values.SelectMany(n => n.Parameters).Should().ContainSingle().Which.Spec.Should().BeNull("absent means not recorded");
        DocumentCaptureValidator.Validate(before).Should().BeEmpty();
        CanonicalJson.Serialize(before).Should().NotContain("\"spec\"");
        DocumentCaptureComparer.Content.Equals(before, after).Should().BeTrue();
        DocumentCaptureComparer.Content.GetHashCode(before).Should().Be(DocumentCaptureComparer.Content.GetHashCode(after));
        DocumentCaptureComparer.Instance.Equals(before, after).Should().BeFalse("that one compares bytes");
    }

    [Theory]
    [InlineData("v1.capture.json")]
    [InlineData("v1-geometry.capture.json")]
    public void A_file_without_types_and_coverage_has_null_for_both_and_does_not_gain_them(string fixture)
    {
        var text = File.ReadAllText(Path.Combine(Fixtures, "Versions", fixture)).Replace("\r\n", "\n");

        var capture = DocumentCaptureFile.Parse(text);

        capture.Types.Should().BeNull("absent means not recorded");
        capture.Coverage.Should().BeNull();
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
        CanonicalJson.Serialize(capture).Should().NotContain("\"types\"").And.NotContain("\"coverage\"");
    }

    [Fact]
    public void The_frozen_v1_fixture_keeps_its_data()
    {
        var capture = DocumentCaptureFile.Read(Path.Combine(Fixtures, "Versions", "v1.capture.json"));

        capture.Source.Should().Be("frozen-v1.rvt");
        capture.RevitVersion.Should().Be("2024");
        capture.ScopeManifestHash.Should().Be("c0ffee");
        capture.CapturedUtc.Should().Be(new DateTime(2026, 12, 18, 9, 30, 0, DateTimeKind.Utc));
        capture.Warnings.Should().Contain("Frozen schema v1 sample.");
        capture.Geometry.Should().ContainSingle().Which.Value.Summary!.FaceSurfaceTypes["Plane"].Should().Be(6);
        capture.Nodes.Should().HaveCount(2);

        var wall = capture.Nodes[FrozenWall];
        wall.Class.Should().Be("Autodesk.Revit.DB.Wall");
        wall.Category.Should().Be("OST_Walls");
        wall.Name.Should().Be("Frozen wall");
        wall.Members["LevelId"].Ref.Should().EndWith("00000002");
        wall.Members["Location"].Kind.Should().Be(ValueKinds.Denied);
        var height = wall.Parameters.Should().ContainSingle().Subject;
        height.Key.Should().Be("WALL_USER_HEIGHT_PARAM");
        height.Value!.AsDouble.Should().Be(9.8425196850393704);
    }

    // ---- the upgrade chain ----

    /// <summary>
    /// A stand-in v2 that renames an envelope field. Reading
    /// through it proves the chain runs on read, not only when called directly.
    /// </summary>
    [Fact]
    public void An_older_capture_is_upgraded_on_read()
    {
        var upgrader = new DocumentCaptureUpgrader(2, new DocumentCaptureUpgradeStep(1, root =>
        {
            root["source"] = root["oldSource"]!.DeepClone();
            root.Remove("oldSource");
        }));

        var capture = DocumentCaptureFile.Parse(Minimal("1", "\"oldSource\":\"a.rvt\",\"revitVersion\":\"2024\""), upgrader);

        capture.SchemaVersion.Should().Be(2);
        capture.Source.Should().Be("a.rvt");
        capture.RevitVersion.Should().Be("2024", "what a step does not touch is carried over");
    }

    [Fact]
    public void An_upgrade_records_what_the_old_version_could_not_hold_as_unknown()
    {
        const string warning = "Upgraded from schema v1, which had no coverage: unknown here rather than none.";
        var upgrader = new DocumentCaptureUpgrader(2, new DocumentCaptureUpgradeStep(1, root =>
            root["warnings"]!.AsArray().Add(warning)));

        var capture = DocumentCaptureFile.Parse(Minimal("1", "\"warnings\":[\"first\"]"), upgrader);

        capture.Warnings.Should().Equal("first", warning);
    }

    /// <summary>Given out of order, with one step before the file's version and one past the target.</summary>
    [Fact]
    public void Steps_run_in_order_from_the_declared_version_and_stop_at_the_target()
    {
        var ran = new List<string>();
        DocumentCaptureUpgradeStep Step(int from) =>
            new(from, root => ran.Add($"{from} saw {root["schemaVersion"]}"));
        var upgrader = new DocumentCaptureUpgrader(4, Step(4), Step(3), Step(1), Step(2));

        var upgraded = upgrader.Upgrade(Minimal("2"));

        ran.Should().Equal("2 saw 2", "3 saw 3");
        DocumentCaptureUpgrader.ReadDeclaredVersion(upgraded).Should().Be(4);
    }

    [Fact]
    public void A_missing_step_is_an_error_and_no_step_runs()
    {
        var ran = false;
        var upgrader = new DocumentCaptureUpgrader(3, new DocumentCaptureUpgradeStep(1, _ => ran = true));

        var act = () => DocumentCaptureFile.Parse(Minimal("1"), upgrader);

        act.Should().Throw<NotSupportedException>()
            .WithMessage("*v1 cannot be upgraded to v3*no step from v2 to v3*");
        ran.Should().BeFalse();
    }

    [Fact]
    public void A_current_capture_is_not_touched()
    {
        var upgrader = new DocumentCaptureUpgrader(2,
            new DocumentCaptureUpgradeStep(1, _ => throw new InvalidOperationException("must not run")));
        var json = Minimal("2", "\"unknown\" : 1");

        upgrader.Upgrade(json).Should().BeSameAs(json);
    }

    [Fact]
    public void A_failing_step_is_reported_with_its_versions_and_cause()
    {
        foreach (var cause in new Exception[] { new NullReferenceException("n"), new InvalidOperationException("i"), new KeyNotFoundException("k") })
        {
            var upgrader = new DocumentCaptureUpgrader(3,
                new DocumentCaptureUpgradeStep(1, _ => { }), new DocumentCaptureUpgradeStep(2, _ => throw cause));

            var act = () => DocumentCaptureFile.Parse(Minimal("1"), upgrader);

            act.Should().Throw<JsonException>().WithMessage("*from v2 to v3*")
                .Which.InnerException.Should().BeSameAs(cause);
        }
    }

    [Fact]
    public void Running_out_of_memory_in_a_step_is_not_blamed_on_the_file()
    {
        var upgrader = new DocumentCaptureUpgrader(2, new DocumentCaptureUpgradeStep(1, _ => throw new OutOfMemoryException()));

        var act = () => DocumentCaptureFile.Parse(Minimal("1"), upgrader);

        act.Should().Throw<OutOfMemoryException>();
    }

    [Fact]
    public void An_upgrade_leaves_one_version_however_the_file_spelled_it()
    {
        var upgrader = new DocumentCaptureUpgrader(2, new DocumentCaptureUpgradeStep(1, _ => { }));

        var upgraded = upgrader.Upgrade("{\"SchemaVersion\":1,\"kind\":\"project\"}");

        DocumentCaptureUpgrader.ReadDeclaredVersion(upgraded).Should().Be(2);
    }

    [Fact]
    public void A_repeated_key_met_during_an_upgrade_is_a_bad_file()
    {
        var upgrader = new DocumentCaptureUpgrader(2, new DocumentCaptureUpgradeStep(1, _ => { }));

        var act = () => upgrader.Upgrade(Minimal("1", "\"source\":\"a\",\"source\":\"b\""));

        act.Should().Throw<JsonException>().WithMessage("*from v1 to v2*source*");
    }

    // ---- newer versions ----

    [Fact]
    public void Reading_a_newer_capture_fails_naming_both_versions()
    {
        var act = () => ReadText(Minimal((Current + 6).ToString()));

        act.Should().Throw<NotSupportedException>().WithMessage($"*v{Current + 6}*up to v{Current}.*");
    }

    /// <summary>What <c>srvt validate</c> relies on: the version is one problem in its list.</summary>
    [Fact]
    public void Parsing_a_newer_capture_leaves_the_version_for_the_validator()
    {
        var capture = DocumentCaptureFile.Parse(Minimal((Current + 6).ToString()));

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle()
            .Which.Should().Be($"schemaVersion is {Current + 6}, expected {Current}.");
    }

    [Fact]
    public void A_newer_capture_the_model_cannot_hold_fails_naming_both_versions()
    {
        var act = () => DocumentCaptureFile.Parse(Minimal((Current + 6).ToString(), "\"nodes\":[]"));

        act.Should().Throw<NotSupportedException>().WithMessage($"*v{Current + 6}*up to v{Current}.*")
            .WithInnerException<JsonException>();
    }

    [Theory]
    [InlineData("2147483648")]
    [InlineData("99999999999999999999999999999999")]
    public void A_version_too_large_for_an_int_is_newer(string version)
    {
        var parse = () => DocumentCaptureFile.Parse(Minimal(version));
        var read = () => ReadText(Minimal(version));

        parse.Should().Throw<NotSupportedException>().WithMessage($"*v{version} is newer*up to v{Current}.*");
        read.Should().Throw<NotSupportedException>().WithMessage($"*v{version} is newer*up to v{Current}.*");
    }

    [Fact]
    public void Writing_a_capture_that_is_not_current_is_refused_and_writes_nothing()
    {
        var path = Path.Combine(Path.GetTempPath(), "srvt-version-" + Guid.NewGuid().ToString("N") + ".json");
        var newer = DocumentCaptureFile.Parse(Minimal((Current + 6).ToString()));

        var act = () => DocumentCaptureFile.Write(newer, path);

        act.Should().Throw<InvalidOperationException>().WithMessage($"*v{Current + 6}*only v{Current}.");
        File.Exists(path).Should().BeFalse();
    }

    // ---- other kinds ----

    /// <summary>The kind is the problem to report; a version rule must not hide it.</summary>
    [Theory]
    [InlineData("{\"kind\":\"sheet\"}")]
    [InlineData("{\"kind\":\"sheet\",\"schemaVersion\":0}")]
    [InlineData("{\"kind\":\"sheet\",\"schemaVersion\":7}")]
    public void Version_rules_do_not_apply_to_another_kind(string json)
    {
        foreach (var capture in new[] { DocumentCaptureFile.Parse(json), ReadText(json) })
        {
            capture.Kind.Should().Be("sheet");
            DocumentCaptureValidator.Validate(capture, json).Should().Contain(problem => problem.StartsWith("kind is 'sheet'"));
        }
    }

    // ---- no usable version ----

    [Theory]
    [InlineData("\"schemaVersion\":1,\"SchemaVersion\":1")]
    [InlineData("\"SchemaVersion\":1,\"schemaVersion\":7")]
    [InlineData("\"schemaVersion\":1,\"schemaVersion\":1")]
    [InlineData("\"schemaVersion\":null,\"schemaVersion\":1")]
    public void A_repeated_version_is_rejected(string versions)
    {
        var json = $"{{\"kind\":\"project\",{versions}}}";
        var parse = () => DocumentCaptureFile.Parse(json);
        var read = () => ReadText(json);

        // A name given twice as it is, the checks of the text refuse first (docs/FORMAT.md, "Limits"); in another case,
        // the rule of top-level names.
        var message = versions.Contains("SchemaVersion")
            ? "The top-level name 'SchemaVersion' is 'schemaVersion' in another case*"
            : "*gives the name 'schemaVersion' twice*";
        parse.Should().Throw<JsonException>().WithMessage(message);
        read.Should().Throw<JsonException>().WithMessage(message);
    }

    [Theory]
    [InlineData("{\"kind\":\"project\"}")]
    [InlineData("{\"kind\":\"project\",\"schemaVersion\":null}")]
    [InlineData("{\"kind\":\"project\",\"nodes\":{\"a\":{\"schemaVersion\":1}}}")]
    public void A_missing_version_is_rejected_not_assumed(string json)
    {
        var parse = () => DocumentCaptureFile.Parse(json);
        var read = () => ReadText(json);

        parse.Should().Throw<JsonException>().WithMessage("*no schemaVersion*");
        read.Should().Throw<JsonException>().WithMessage("*no schemaVersion*");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("-2147483649")]
    [InlineData("1.5")]
    [InlineData("\"1\"")]
    [InlineData("true")]
    [InlineData("{}")]
    public void A_version_that_is_not_a_positive_integer_is_rejected(string version)
    {
        var parse = () => DocumentCaptureFile.Parse(Minimal(version));
        var read = () => ReadText(Minimal(version));

        parse.Should().Throw<JsonException>().WithMessage($"*schemaVersion is {version}; it must be an integer*");
        read.Should().Throw<JsonException>().WithMessage($"*schemaVersion is {version}; it must be an integer*");
    }

    // ---- what readers ignore and preserve ----

    [Fact]
    public void Unknown_fields_are_ignored_on_read_and_lost_on_write()
    {
        var root = JsonNode.Parse(CanonicalJson.Serialize(SampleCapture.Populated()))!.AsObject();
        root["futureField"] = 1;
        root["nodes"]![SampleCapture.WallId]!["futureField"] = 1;
        root["nodes"]![SampleCapture.WallId]!["members"]!["Width"]!["futureField"] = 1;
        var json = root.ToJsonString();

        var capture = DocumentCaptureFile.Parse(json);

        DocumentCaptureValidator.Validate(capture, json).Should().BeEmpty();
        CanonicalJson.Serialize(capture).Should().Be(CanonicalJson.Serialize(SampleCapture.Populated()));
    }

    /// <summary>Map keys and kind strings are data, so content this library has never seen survives.</summary>
    [Fact]
    public void Unknown_members_and_value_kinds_are_preserved()
    {
        var json = Minimal("1", "\"nodes\":{\"a\":{\"members\":{\"FutureMember\":{\"kind\":\"futureKind\",\"asString\":\"x\"}}}}");

        var capture = DocumentCaptureFile.Parse(json);
        var restored = DocumentCaptureFile.Parse(CanonicalJson.Serialize(capture));

        DocumentCaptureValidator.Validate(capture, json).Should().BeEmpty();
        var value = restored.Nodes["a"].Members["FutureMember"];
        value.Kind.Should().Be("futureKind");
        value.AsString.Should().Be("x");
    }

    [Fact]
    public void Display_is_informational_and_never_validated()
    {
        var capture = SampleCapture.Populated();
        var parameters = capture.Nodes.Values.SelectMany(node => node.Parameters).ToList();
        parameters.Should().Contain(parameter => parameter.Display != null);

        foreach (var parameter in parameters) parameter.Display = "not the value";
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();

        foreach (var parameter in parameters) parameter.Display = null;
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
    }

    // ---- harness ----

    /// <summary>
    /// A version 1 fixture as the model writes it after reading: only the number changes, because the step from v1
    /// only stamps it (docs/SCHEMA-V2-DESIGN.md, "Upgrade and compatibility").
    /// </summary>
    private static string AsCurrent(string v1) =>
        v1.Replace("\n  \"schemaVersion\": 1,\n", $"\n  \"schemaVersion\": {Current},\n", StringComparison.Ordinal);

    private static string Minimal(string version, string? extra = null) =>
        $"{{\"kind\":\"project\",\"schemaVersion\":{version}{(extra is null ? "" : "," + extra)}}}";

    private static DocumentCapture ReadText(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), "srvt-version-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        try
        {
            return DocumentCaptureFile.Read(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
