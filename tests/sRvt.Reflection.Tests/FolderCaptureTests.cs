using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using sRvt.Addin;

namespace sRvt.Reflection.Tests;

/// <summary>Capture Document for a folder: which files it takes, where they go, and that one bad file costs only itself.</summary>
public sealed class FolderCaptureTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sRvt-folder-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly FolderCaptureRequest _request;

    public FolderCaptureTests()
    {
        _request = new FolderCaptureRequest { Source = Path.Combine(_root, "in"), Destination = Path.Combine(_root, "out") };
        Directory.CreateDirectory(_request.Source);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Add(params string[] names)
    {
        foreach (string name in names)
            Touch(Path.Combine(_request.Source, Path.Combine(name.Split('/'))));
    }

    private static void Touch(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
    }

    private string Out(string name) => Path.Combine(_request.Destination, Path.Combine(name.Split('/')));

    private static FolderCaptureResult Captured(FolderCaptureFile file)
    {
        Touch(file.Target);
        return new FolderCaptureResult(FolderCaptureOutcome.Captured);
    }

    private static void Finish(FolderCaptureRun run)
    {
        while (run.Next is not null) run.Step();
    }

    [Fact]
    public void Files_of_subfolders_go_to_the_same_place_under_the_destination()
    {
        Add("b.rfa", "a.RVT", "sub/deep/a.rfa", "notes.txt", "a.rvt.bak", "c.rfax");

        FolderCapturePlan plan = FolderCapturePlan.Find(_request);

        plan.Files.Select(f => f.Target).Should().Equal(Out("a.project.zip"), Out("b.family.json"), Out("sub/deep/a.family.json"));
        plan.Files.Select(f => f.IsProject).Should().Equal(true, false, false);
        plan.Files[2].Name.Should().Be(Path.Combine("sub", "deep", "a.rfa"));
        Directory.Exists(_request.Destination).Should().BeFalse("finding files writes nothing");
    }

    [Theory]
    [InlineData(true, false, "a.rfa")]
    [InlineData(false, true, "a.rvt")]
    public void Only_the_ticked_kinds_are_taken(bool families, bool projects, string expected)
    {
        Add("a.rfa", "a.rvt");
        _request.Families = families;
        _request.Projects = projects;

        FolderCapturePlan.Find(_request).Files.Select(f => f.Name).Should().Equal(expected);
    }

    [Fact]
    public void Backups_of_Revit_are_left_out_and_counted()
    {
        Add("door.rfa", "door.0001.rfa", "tower.0012.rvt", "size.100.rfa", "door 0001.rfa");

        FolderCapturePlan plan = FolderCapturePlan.Find(_request);

        plan.Files.Select(f => f.Name).Should().BeEquivalentTo("door.rfa", "size.100.rfa", "door 0001.rfa");
        plan.Backups.Should().Be(2);
        new FolderCaptureRun(plan, false, Captured).ShortReport.Should().Contain("Left out 2 backup");
    }

    [Fact]
    public void A_request_says_what_is_missing()
    {
        _request.Problem.Should().BeNull();
        new FolderCaptureRequest { Destination = _request.Destination }.Problem.Should().Contain("source");
        new FolderCaptureRequest { Source = Path.Combine(_root, "none"), Destination = _request.Destination }.Problem.Should().Contain("does not exist");
        new FolderCaptureRequest { Source = _request.Source }.Problem.Should().Contain("destination");
        new FolderCaptureRequest { Source = _request.Source, Destination = "captures" }.Problem.Should().Contain("full path");
        new FolderCaptureRequest { Source = _request.Source, Destination = _request.Destination, Families = false, Projects = false }
            .Problem.Should().Contain("Tick");
    }

    [Fact]
    public void A_file_that_fails_costs_only_itself_and_is_in_the_report()
    {
        Add("a.rfa", "b.rfa", "c.rfa");
        var run = new FolderCaptureRun(FolderCapturePlan.Find(_request), false,
            file => file.Name == "b.rfa" ? throw new InvalidOperationException("corrupt") : Captured(file));

        Finish(run);
        string where = run.WriteReport();

        run.Instruction.Should().Contain("some files failed");
        run.ShortReport.Should().Contain("Captured 2 of 3").And.Contain("Failed (1)").And.Contain("b.rfa").And.Contain("corrupt");
        File.Exists(Out("c.family.json")).Should().BeTrue();
        where.Should().Contain(Out(FolderCaptureRun.ReportName));
        File.ReadAllText(Out(FolderCaptureRun.ReportName)).Should().Contain("Captured (2)").And.Contain("c.rfa");
    }

    [Theory]
    [InlineData(true, "b.rfa")]
    [InlineData(false, "a.rfa", "b.rfa")]
    public void Captures_that_are_there_are_kept_or_replaced(bool keep, params string[] read)
    {
        Add("a.rfa", "b.rfa");
        Touch(Out("a.family.json"));
        FolderCapturePlan plan = FolderCapturePlan.Find(_request);
        plan.Existing.Select(f => f.Name).Should().Equal("a.rfa");
        var seen = new List<string>();

        Finish(new FolderCaptureRun(plan, keep, file =>
        {
            seen.Add(file.Name);
            return Captured(file);
        }));

        seen.Should().Equal(read);
    }

    [Fact]
    public void A_stopped_run_says_what_it_did_not_reach()
    {
        Add(Enumerable.Range(10, 30).Select(i => $"f{i}.rfa").ToArray());
        var run = new FolderCaptureRun(FolderCapturePlan.Find(_request), false, Captured);

        run.Step();

        run.Instruction.Should().Be("Stopped after 1 of 30 files");
        run.ShortReport.Should().Contain("Not reached (29)").And.Contain("and 19 more").And.NotContain("f39.rfa");
        run.FullReport.Should().Contain("f39.rfa");
    }
}
