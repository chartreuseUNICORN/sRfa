using System;
using System.IO;
using System.Reflection;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary>
/// <c>srvt show</c> and <c>srvt validate</c> run in-process through the exe's entry point:
/// a project capture is routed to the capture reader by its <c>kind</c>, and a family file — which
/// has no <c>kind</c> — still takes the family path with the same output and exit codes.
/// </summary>
/// <remarks>
/// Console redirection is process-global, so this class runs in a non-parallel collection.
/// </remarks>
[Collection(CliCollection.Name)]
public class CliTests
{
    private static readonly string TestData = Path.Combine(AppContext.BaseDirectory, "TestData");
    private static readonly string CaptureFixture = Path.Combine(TestData, "ProjectCapture", "small.capture.json");

    [Fact]
    public void The_capture_fixture_is_the_canonical_serialization_of_the_sample()
    {
        File.ReadAllText(CaptureFixture).Should().Be(CanonicalJson.Serialize(SampleCapture.Populated()));
    }

    [Fact]
    public void Show_summarises_a_project_capture()
    {
        var (exit, stdout, stderr) = Run("show", CaptureFixture);

        exit.Should().Be(0, stderr);
        stdout.Should().Be(string.Join("\n",
            @"C:\projects\small.rvt",
            "  kind            project",
            "  schema          v2 (document capture)",
            "  revit version   2025",
            "  captured        2026-07-23T12:57:58.2860283Z",
            "  scope manifest  c0ffee00c0ffee00c0ffee00c0ffee00c0ffee00c0ffee00c0ffee00c0ffee00",
            "  scope           all elements, geometry full, selected by 1 classes, 1 categories, 1 views, 1 uniqueIds",
            "",
            "  nodes           3  (Autodesk.Revit.DB.Level 1, Autodesk.Revit.DB.Wall 1, Autodesk.Revit.DB.WallType 1)",
            "  parameters      4",
            "  geometry blobs  1",
            "",
            "  1 capture warning(s):",
            "    - Wall 60f91daf-...-0001fd0c: member Secret was disabled by a descriptor.",
            "").Replace("\n", Environment.NewLine));
    }

    [Fact]
    public void Validate_passes_a_well_formed_capture()
    {
        var (exit, stdout, _) = Run("validate", CaptureFixture);

        exit.Should().Be(0);
        stdout.Should().Be($"{CaptureFixture}: ok{Environment.NewLine}");
    }

    [Fact]
    public void A_capture_whose_shapes_were_not_tested_validates_and_says_so()
    {
        var capture = SampleCapture.Populated();
        capture.Scope!.RebuildTested = false;

        var (exit, stdout, _) = RunOnCapture(capture, "validate");
        exit.Should().Be(0, stdout);
        stdout.Should().EndWith($": ok{Environment.NewLine}");

        (exit, stdout, _) = RunOnCapture(capture, "show");
        exit.Should().Be(0);
        stdout.Should().Contain("  scope           all elements, geometry full (shapes not tested by rebuilding), selected by");
        Run("show", CaptureFixture).Stdout.Should().NotContain("not tested", "absent, as in older files, means tested");
    }

    [Fact]
    public void Validate_fails_a_scope_that_says_the_shapes_were_tested()
    {
        var capture = SampleCapture.Populated();
        capture.Scope!.RebuildTested = true;

        var (exit, stdout, _) = RunOnCapture(capture, "validate");

        exit.Should().Be(1);
        stdout.Should().Contain("scope.rebuildTested is true");
    }

    [Theory]
    [InlineData("summary")]
    [InlineData("none")]
    public void Convert_below_full_geometry_drops_the_rebuild_note(string level)
    {
        var capture = SampleCapture.Populated();
        capture.Scope!.RebuildTested = false;
        var source = TempFile(CanonicalJson.Serialize(capture));
        var reduced = Path.Combine(Path.GetTempPath(), "srvt-cli-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var (exit, _, stderr) = Run("convert", source, "--geometry", level, "-o", reduced);
            exit.Should().Be(0, stderr);
            File.ReadAllText(reduced).Should().NotContain("rebuildTested");

            (exit, var stdout, _) = Run("validate", reduced);
            exit.Should().Be(0, stdout);
            Run("show", reduced).Stdout.Should().NotContain("not tested");
        }
        finally
        {
            File.Delete(source);
            File.Delete(reduced);
        }
    }

    [Fact]
    public void Validate_fails_untested_shapes_with_geometry_below_full_and_show_says_nothing()
    {
        var capture = SampleCapture.Populated();
        capture.Scope!.RebuildTested = false;
        capture.Scope.Geometry = GeometryLevels.None;
        capture.Geometry.Clear();
        foreach (var node in capture.Nodes.Values) node.Geometry = null;

        var (exit, stdout, _) = RunOnCapture(capture, "validate");
        exit.Should().Be(1);
        stdout.Should().Contain("scope.rebuildTested is false, but scope.geometry is 'none'");
        RunOnCapture(capture, "show").Stdout.Should().NotContain("not tested");
    }

    [Fact]
    public void Validate_fails_a_capture_with_a_dangling_ref()
    {
        var capture = SampleCapture.Populated();
        capture.Nodes.Remove(SampleCapture.TypeId);

        var (exit, stdout, _) = RunOnCapture(capture, "validate");

        exit.Should().Be(1);
        stdout.Should().Contain("2 problem(s)")
            .And.Contain($".members['WallType'] refers to '{SampleCapture.TypeId}'")
            .And.Contain($".parameters[1].value refers to '{SampleCapture.TypeId}'");
    }

    [Fact]
    public void Validate_fails_a_duplicate_key_that_only_the_text_shows()
    {
        var json = CanonicalJson.Serialize(SampleCapture.Populated());
        var entry = $"\"{SampleCapture.LevelId}\": {{";
        var path = TempFile(json.Replace(entry, $"\"{SampleCapture.LevelId}\": {{}},\n    {entry}"));
        try
        {
            // A key given twice is refused by the checks of the text, as every reader refuses it (docs/FORMAT.md, "Limits").
            var (exit, _, stderr) = Run("validate", path);

            exit.Should().Be(3);
            stderr.Should().Contain($"gives the key '{SampleCapture.LevelId}' twice in $['nodes']");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void An_unknown_kind_fails_validate_and_is_refused_by_show()
    {
        var capture = SampleCapture.Populated();
        capture.Kind = "drawing";

        var (validateExit, validateOut, _) = RunOnCapture(capture, "validate");
        validateExit.Should().Be(1);
        validateOut.Should().Contain("kind is 'drawing'");

        var (showExit, _, showErr) = RunOnCapture(capture, "show");
        showExit.Should().Be(3);
        showErr.Should().Contain("document kind 'drawing' is not supported");
    }

    [Fact]
    public void An_unknown_schema_version_fails_validate()
    {
        var capture = SampleCapture.Populated();
        capture.SchemaVersion = 7;

        var (exit, stdout, _) = RunOnCapture(capture, "validate");

        exit.Should().Be(1);
        stdout.Should().Contain("schemaVersion is 7, expected 2.");
    }

    /// <summary>
    /// A capture's numeric schemaVersion would let the famref reader accept it as an empty family,
    /// so the family-only verbs refuse it instead.
    /// </summary>
    [Fact]
    public void Diff_and_migrate_refuse_a_capture()
    {
        var family = Path.Combine(TestData, "FamRef", "small.famref.json");

        var (diffExit, _, diffErr) = Run("diff", family, CaptureFixture);
        diffExit.Should().Be(3);
        diffErr.Should().Contain("project captures are not supported");

        var (migrateExit, migrateOut, migrateErr) = Run("migrate", CaptureFixture);
        migrateExit.Should().Be(3);
        migrateOut.Should().BeEmpty();
        migrateErr.Should().Contain("nothing to migrate");
    }

    /// <summary>Verifier B1 through the CLI: a case-variant envelope key no longer validates "ok".</summary>
    [Fact]
    public void Validate_fails_a_case_variant_duplicate_envelope_key()
    {
        var path = TempFile(
            "{\"kind\":\"project\",\"schemaVersion\":1," +
            "\"nodes\":{\"a\":{\"members\":{\"m\":{\"kind\":\"ref\",\"ref\":\"zzz\"}}}}," +
            "\"Nodes\":{\"b\":{}}}");
        try
        {
            var (exit, stdout, _) = Run("validate", path);

            exit.Should().Be(1);
            stdout.Should().Contain("The top-level name 'Nodes' is 'nodes' in another case");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Verifier N2: as at 346ed48, the first file's error is reported before the second file is
    /// looked at.
    /// </summary>
    [Fact]
    public void Diff_reports_the_first_files_error_first()
    {
        var path = TempFile("[1]");
        try
        {
            var (exit, _, stderr) = Run("diff", path, "no-such-file.json");

            exit.Should().Be(3);
            stderr.Should().Be($"error: A family document must be a JSON object.{Environment.NewLine}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---- family files: unchanged ----

    [Fact]
    public void Diff_of_a_family_file_against_itself_still_reports_no_changes()
    {
        var family = Path.Combine(TestData, "FamRef", "small.famref.json");

        var (exit, _, stderr) = Run("diff", family, family);

        exit.Should().Be(0, stderr);
    }

    [Fact]
    public void Show_on_a_family_file_is_unchanged()
    {
        var path = Path.Combine(TestData, "FamRef", "small.famref.json");

        var (exit, stdout, _) = Run("show", path);

        exit.Should().Be(0);
        stdout.Should().StartWith(string.Join(Environment.NewLine,
            "small",
            "  source format   famref sidecar / canonical (promoted)",
            "  schema          v2 (canonical)",
            "  category        Generic Models",
            "  revit version   2024",
            "  captured        2026-07-23T12:57:58.2860283Z"));
        stdout.Should().Contain("  elements        10  (Material 7, Reference Plane 3)");
    }

    [Theory]
    [InlineData("FamRef", "small.famref.json")]
    [InlineData("ForgeManifest", "GA_Target_R22.json")]
    [InlineData("Capture", "ME_SingleDuctTerminalUnit_R24.family.json")]
    public void Validate_on_a_family_file_is_unchanged(string dir, string file)
    {
        var path = Path.Combine(TestData, dir, file);

        var (exit, stdout, _) = Run("validate", path);

        exit.Should().Be(0);
        stdout.Should().Be($"{path}: ok{Environment.NewLine}");
    }

    [Fact]
    public void Validate_checks_the_members_of_a_combination()
    {
        var family = SampleFamily.Populated();
        var combination = family.Elements[1];
        combination.Members!.AddRange([combination.Members[0], "missing", combination.UniqueId!]);
        var path = TempFile(CanonicalJson.Serialize(family));
        try
        {
            var (exit, stdout, stderr) = Run("validate", path);

            exit.Should().NotBe(0);
            (stdout + stderr).Should()
                .Contain($"element '{combination.UniqueId}' lists member '{combination.Members[0]}' twice.")
                .And.Contain($"element '{combination.UniqueId}' lists member 'missing', which is not among the elements.")
                .And.Contain($"element '{combination.UniqueId}' lists itself as a member.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Validate_checks_the_geometry_of_a_family_file()
    {
        var family = SampleFamily.Populated();
        family.Geometry!.Clear();
        var path = TempFile(CanonicalJson.Serialize(family));
        try
        {
            var (exit, stdout, stderr) = Run("validate", path);

            exit.Should().NotBe(0);
            (stdout + stderr).Should().Contain($"names shape '{SampleCapture.GeometryHash}', which has no geometry entry.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_missing_file_keeps_its_message_and_exit_code()
    {
        var (exit, _, stderr) = Run("show", "no-such-file.json");

        exit.Should().Be(3);
        stderr.Should().Be($"error: No such file: no-such-file.json{Environment.NewLine}");
    }

    [Fact]
    public void A_non_object_document_keeps_the_family_reader_message()
    {
        var path = TempFile("[1]");
        try
        {
            var (exit, _, stderr) = Run("show", path);

            exit.Should().Be(3);
            stderr.Should().Be($"error: A family document must be a JSON object.{Environment.NewLine}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---- harness ----

    private static (int Exit, string Stdout, string Stderr) RunOnCapture(DocumentCapture capture, string verb)
    {
        var path = TempFile(CanonicalJson.Serialize(capture));
        try
        {
            return Run(verb, path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string TempFile(string contents)
    {
        var path = Path.Combine(Path.GetTempPath(), "srvt-cli-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, contents);
        return path;
    }

    internal static (int Exit, string Stdout, string Stderr) Run(params string[] args)
    {
        var entry = Assembly.Load(new AssemblyName("srvt")).EntryPoint
                    ?? throw new InvalidOperationException("srvt has no entry point.");

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            var exit = (int)entry.Invoke(null, new object[] { args })!;
            return (exit, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CliCollection
{
    public const string Name = "srvt CLI (redirects the process console)";
}
