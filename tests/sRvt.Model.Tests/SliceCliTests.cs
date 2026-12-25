using System;
using System.IO;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary>
/// A fetched slice is a capture of its own, and says so wherever counts are shown; its full nodes are those it lists,
/// and a node that was already a stub in its source is none of them.
/// </summary>
[Collection(CliCollection.Name)]
public sealed class SliceCliTests : IDisposable
{
    private const string Wall = "11111111-2222-4333-8444-555555555555-00000001";
    private const string Level = "11111111-2222-4333-8444-555555555555-00000002";
    private const string SliceNote = "a fetched slice";

    private readonly string _directory =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "srvt-slice-" + Guid.NewGuid().ToString("N"))).FullName;

    private readonly string _input;

    public SliceCliTests()
    {
        // The frozen version 2 sample, whose level is a stub.
        _input = In("model.project.json");
        File.Copy(Path.Combine("TestData", "ProjectCapture", "Versions", "v2.capture.json"), _input);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string In(string name) => Path.Combine(_directory, name);

    [Fact]
    public void A_node_that_is_a_stub_in_the_source_is_not_counted_or_listed_as_full()
    {
        var (exit, _, stderr) = CliTests.Run("fetch", _input, Wall, "-o", In("wall.project.json"), "--depth", "all");

        exit.Should().Be(0, stderr);
        stderr.Should().Contain($"wrote {In("wall.project.json")}: 1 full node(s), 1 stub(s), 1 shape(s)");
        DocumentCaptureFile.Read(In("wall.project.json")).Scope!.Selection!.UniqueIds.Should().Equal(Wall);

        (exit, _, stderr) = CliTests.Run("fetch", _input, Level, "-o", In("level.project.json"), "--depth", "0");
        exit.Should().Be(0, stderr);
        stderr.Should().Contain("0 full node(s), 1 stub(s), 0 shape(s)");
        DocumentCaptureFile.Read(In("level.project.json")).Scope!.Selection!.UniqueIds.Should().BeEmpty();
    }

    [Fact]
    public void Every_command_that_shows_counts_says_that_a_slice_is_one()
    {
        CliTests.Run("fetch", _input, Wall, "-o", In("wall.project.json"), "--depth", "0").Exit.Should().Be(0);
        var slice = In("wall.project.json");

        var show = CliTests.Run("show", slice);
        show.Exit.Should().Be(0, show.Stderr);
        show.Stdout.Should().Contain($"({SliceNote}: 1 full node(s), the rest stubs)");

        var coverage = CliTests.Run("coverage", slice);
        coverage.Exit.Should().Be(0, coverage.Stderr);
        coverage.Stdout.Should().Contain(SliceNote);

        var validate = CliTests.Run("validate", slice);
        validate.Exit.Should().Be(0, validate.Stdout);
        validate.Stdout.Should().Contain($"{slice}: ok ({SliceNote}: 1 full node(s), the rest stubs)");

        var index = CliTests.Run("index", slice);
        index.Exit.Should().Be(0, index.Stderr);
        index.Stderr.Should().Contain("note: this is a fetched slice of 1 full node(s)");

        var query = CliTests.Run("query", slice, "--class", "Wall");
        query.Exit.Should().Be(0, query.Stderr);
        query.Stderr.Should().Contain("note: this is a fetched slice of 1 full node(s)");
    }

    [Fact]
    public void A_whole_capture_is_not_called_a_slice()
    {
        CliTests.Run("show", _input).Stdout.Should().NotContain(SliceNote);
        CliTests.Run("coverage", _input).Stdout.Should().NotContain(SliceNote);
        CliTests.Run("validate", _input).Stdout.Should().Be($"{_input}: ok" + Environment.NewLine);
        CliTests.Run("query", _input, "--class", "Wall").Stderr.Should().NotContain("fetched slice");
    }

    [Fact]
    public void The_library_says_whether_a_capture_is_a_slice_from_what_the_file_states()
    {
        CliTests.Run("fetch", _input, Wall, "-o", In("wall.project.json"), "--depth", "0").Exit.Should().Be(0);

        CaptureFetch.IsFetchedSlice(DocumentCaptureFile.Read(In("wall.project.json"))).Should().BeTrue();
        CaptureFetch.IsFetchedSlice(DocumentCaptureFile.Read(_input)).Should().BeFalse();
        DocumentCaptureValidator.TryValidateFile(In("wall.project.json"), out _, out var envelope).Should().BeTrue();
        CaptureFetch.IsFetchedSlice(envelope!).Should().BeTrue();
    }

    [Fact]
    public void Validate_on_the_command_line_reports_what_the_library_reports()
    {
        // A null table: a problem the library's validation reports, which reading the capture refuses in the same words.
        var text = File.ReadAllText(_input).Replace(
            $"\"Autodesk.Revit.DB.Level\":{{\n\"{Level}\":{{\"members\":{{}},\"name\":\"Level 1\",\"parameters\":[],\"stub\":true}}\n}}",
            "\"Autodesk.Revit.DB.Level\":null");
        File.WriteAllText(In("null-table.json"), text);
        const string Message = "tables['Autodesk.Revit.DB.Level'] is null; a table is an object of rows.";

        var validate = CliTests.Run("validate", In("null-table.json"));
        validate.Exit.Should().Be(1, validate.Stderr);
        validate.Stdout.Should().Contain("  - " + Message);
        foreach (var command in new[] { "show", "coverage" })
        {
            var run = CliTests.Run(command, In("null-table.json"));
            run.Exit.Should().Be(3, command);
            run.Stderr.Should().Contain(Message, command);
        }
    }
}
