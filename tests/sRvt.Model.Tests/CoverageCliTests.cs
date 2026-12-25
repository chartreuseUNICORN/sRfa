using System;
using System.IO;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

[Collection(CliCollection.Name)]
public class CoverageCliTests
{
    private static (int Exit, string Stdout, string Stderr) RunOn(DocumentCapture capture, string verb, string extension = ".json")
    {
        var path = Path.Combine(Path.GetTempPath(), "srvt-coverage-" + Guid.NewGuid().ToString("N") + extension);
        try
        {
            CanonicalJson.WriteFile(capture, path);
            return CliTests.Run(verb, path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines) + Environment.NewLine;

    [Theory]
    [InlineData(".json")]
    [InlineData(".json.gz")]
    public void Coverage_lists_every_class_and_the_areas(string extension)
    {
        var (exit, stdout, stderr) = RunOn(SampleCapture.Populated(), "coverage", extension);

        stderr.Should().BeEmpty();
        exit.Should().Be(0);
        stdout.Should().Be(Lines(
            @"C:\projects\small.rvt",
            "",
            "  class                       present  captured  geometry only     stub  not captured",
            "  Autodesk.Revit.DB.Level           4         0              0        1             3",
            "  Autodesk.Revit.DB.Wall            9         1              3        0             5",
            "  Autodesk.Revit.DB.WallType        1         1              0        0             0",
            "  total                            14         2              3        1             8",
            "",
            "  Never in a capture with this scope:",
            "    - family internals: A family is a document of its own."));
    }

    [Fact]
    public void Coverage_names_the_members_of_an_area()
    {
        var capture = SampleCapture.Populated();
        capture.Coverage!.NotCaptured[0].Members = ["Autodesk.Revit.DB.Wall.GetExtra"];

        RunOn(capture, "coverage").Stdout.Should().EndWith(Lines(
            "    - family internals: A family is a document of its own.",
            "        Autodesk.Revit.DB.Wall.GetExtra"));
    }

    [Fact]
    public void A_capture_without_the_section_says_so()
    {
        var capture = SampleCapture.Populated();
        capture.Coverage = null;

        var (exit, stdout, _) = RunOn(capture, "coverage");

        exit.Should().Be(0);
        stdout.Should().Be(Lines(@"C:\projects\small.rvt", "", "  coverage is not recorded in this file."));
    }

    [Fact]
    public void Coverage_takes_one_capture()
    {
        CliTests.Run("coverage").Should().Be((2, "", "error: coverage takes exactly one file." + Environment.NewLine));
        CliTests.Run("coverage", "a", "b").Exit.Should().Be(2);
        CliTests.Run("coverage", "no-such-file.json").Exit.Should().Be(3);

        var family = Path.Combine(AppContext.BaseDirectory, "TestData", "FamRef", "small.famref.json");
        var (exit, _, stderr) = CliTests.Run("coverage", family);
        exit.Should().Be(3);
        stderr.Should().Contain("coverage works on project captures only");
    }

    [Theory]
    [InlineData("coverage")]
    [InlineData("show")]
    public void A_newer_capture_or_another_kind_is_refused(string verb)
    {
        var newer = SampleCapture.Populated();
        newer.SchemaVersion = SchemaVersions.DocumentCaptureCurrent + 1;

        var (exit, stdout, stderr) = RunOn(newer, verb);

        exit.Should().Be(3);
        stdout.Should().BeEmpty();
        stderr.Should().Contain("v3").And.Contain("v2").And.Contain("newer");

        var drawing = SampleCapture.Populated();
        drawing.Kind = "drawing";
        RunOn(drawing, verb).Exit.Should().Be(3);
    }

    [Fact]
    public void Show_reads_a_capture_whose_parts_are_null()
    {
        // As text, because writing a capture leaves a null out.
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """{"kind":"project","schemaVersion":1,"nodes":null,"geometry":null,"warnings":null}""");

            var (exit, stdout, stderr) = CliTests.Run("show", file);

            exit.Should().Be(0, stderr);
            stdout.Should().Contain("nodes           0");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Help_names_the_command()
    {
        CliTests.Run("help").Stdout.Should().Contain("srvt coverage <file>");
    }
}
