using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using sRvt.Addin;
using sRvt.Capture.Project;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

/// <summary>
/// The order of Capture Document for a project, and that no value to be removed leaves the process:
/// not in the file, the suggested name, a dialog or an error.
/// </summary>
public sealed class ProjectCaptureFlowTests : IDisposable
{
    private const string Client = "Contoso Holdings";
    private const string Author = "Ada Lovelace";
    private const string Address = "12 Example Street";
    private const string Model = "Contoso Tower";
    private const string ImagePath = @"C:\Users\ada\Pictures\logo.png";
    private static readonly string[] Planted = { "Contoso", "Ada", "ada", "Example Street", "Pictures", "logo" };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sRvt-flow-" + Guid.NewGuid().ToString("N"));

    /// <summary>The flow's temporary files, apart from every other run's, the other runtime's included.</summary>
    private readonly string _temporary = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sRvt-flow-temp-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly List<string> _shown = new();
    private readonly List<string> _suggested = new();
    private readonly CaptureChoices _choices = new() { Remove = true };
    private readonly List<string> _rootFailures = new();
    private Func<DocumentCapture> _capture = Project;
    private int _reads;

    private string Target => Path.Combine(_folder, "out.project.json");
    private string Zipped => Path.Combine(_folder, "out.project.json.gz");
    private string Shown => string.Join("\n", _shown);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        if (Directory.Exists(_temporary)) Directory.Delete(_temporary, recursive: true);
    }

    private static DocumentCapture Project() => new()
    {
        Source = Model, RevitVersion = "2024", ScopeManifestHash = new string('a', 64),
        CapturedUtc = new DateTime(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc),
        Warnings = { $"{Model}: {Client} was read." },
        Nodes =
        {
            ["info"] = new Node
            {
                Class = "Autodesk.Revit.DB.ProjectInfo", Name = "Project Information",
                Members =
                {
                    ["ClientName"] = ValueNode.FromString(Client), ["Author"] = ValueNode.FromString(Author),
                    ["Address"] = ValueNode.FromString(Address)
                }
            },
            ["other"] = new Node
            {
                Class = "Autodesk.Revit.DB.Material", Name = Client,
                Members = { ["Picture"] = ValueNode.FromString(ImagePath), ["Kept"] = ValueNode.FromString("Concrete") }
            }
        }
    };

    private bool Run(Func<string, string?>? ask = null, Func<CaptureChoices?>? choose = null) =>
        new ProjectCaptureFlow(
            choose ?? (() => _choices),
            (ScopeManifest _, NodeSpool nodes, CancellationToken _, out List<string> failures) =>
            {
                _reads++;
                failures = _rootFailures;
                return SpooledCapture.Of(_capture(), nodes);
            },
            name =>
            {
                _suggested.Add(name);
                return ask is null ? Target : ask(name);
            },
            (instruction, content) => _shown.Add(instruction + "\n" + content), _temporary).Run();

    private void NothingWritten() => Directory.Exists(_folder).Should().BeFalse();

    private void NothingPlantedIn(string text)
    {
        foreach (var value in Planted) text.Should().NotContain(value);
    }

    [Fact]
    public void What_is_to_be_removed_is_in_no_output()
    {
        Run().Should().BeTrue();

        var written = File.ReadAllText(Target);
        NothingPlantedIn(written);
        NothingPlantedIn(Shown);
        _suggested.Should().Equal("redacted");
        Directory.GetFiles(_folder).Should().Equal(Target);
        written.Should().Contain("Concrete").And.Contain("redacted: client, location, organization, path, person, project");
        DocumentCaptureValidator.Validate(DocumentCaptureFile.Parse(written), written).Should().BeEmpty();
    }

    [Fact]
    public void The_report_says_what_was_read_what_went_and_the_limits()
    {
        _choices.Shapes = GeometryLevel.Summary;
        _choices.Categories.Remove("person");

        Run();

        Shown.Should().Contain("every element").And.Contain("outline only")
            .And.Contain("  1  Client name").And.Contain("  1  other texts that repeated")
            .And.Contain("Not removed: People").And.Contain(CaptureChoices.RemovalLimits)
            .And.NotContain(_folder);
        File.ReadAllText(Target).Should().Contain(Author).And.NotContain(Client);
    }

    [Fact]
    public void The_suggested_name_is_neutral_also_when_the_name_of_the_model_stays()
    {
        _choices.Categories.Clear();
        _choices.Categories.Add("person");

        Run();

        _suggested.Should().Equal("redacted");
        File.ReadAllText(Target).Should().Contain(Model);
    }

    /// <summary>The bytes the library writes for a capture: version 2 in the lines layout.</summary>
    private static string Lines(DocumentCapture capture)
    {
        using var bytes = new MemoryStream();
        DocumentCaptureFile.Write(capture, bytes, CaptureLayout.Lines);
        return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
    }

    [Fact]
    public void Without_the_removal_the_file_is_the_capture_and_the_report_says_so()
    {
        _choices.Remove = false;

        Run();

        File.ReadAllText(Target).Should().Be(Lines(Project()));
        CanonicalJson.Serialize(DocumentCaptureFile.Read(Target)).Should().Be(CanonicalJson.Serialize(Project()));
        _suggested.Should().Equal(Model);
        Shown.Should().Contain("Wrote " + Target).And.Contain("Nothing was removed");
    }

    /// <summary>Issue 20: the spooled nodes and the checked text are temporary files, and gone once the flow ends.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void No_temporary_file_is_left_behind(bool remove, bool refused)
    {
        _choices.Remove = remove;
        if (refused) _capture = () => { var capture = Project(); capture.Nodes["info"].Members["Dangling"] = ValueNode.FromRef("nowhere"); return capture; };
        Run();

        Shown.Should().Contain(refused ? "nothing was written" : "Captured");
        Directory.GetFiles(_temporary).Should().BeEmpty();
    }

    /// <summary>A killed Revit leaves the checked text, which is the whole capture; a later capture deletes it.</summary>
    [Fact]
    public void A_capture_deletes_the_checked_text_a_killed_one_left()
    {
        var old = Path.Combine(_temporary, ProjectCaptureAttempt.CheckedPrefix + Guid.NewGuid().ToString("N") + ".json");
        var recent = Path.Combine(_temporary, ProjectCaptureAttempt.CheckedPrefix + Guid.NewGuid().ToString("N") + ".json");
        var other = Path.Combine(_temporary, "sRvt-other-" + Guid.NewGuid().ToString("N") + ".json");
        _choices.Remove = false;
        try
        {
            foreach (var path in new[] { old, recent, other })
            {
                File.WriteAllText(path, "{}");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow - TimeSpan.FromDays(2));
            }
            File.SetLastWriteTimeUtc(recent, DateTime.UtcNow - TimeSpan.FromHours(1));

            Run();

            Shown.Should().Contain("Captured");
            File.Exists(old).Should().BeFalse("it is older than a day");
            File.Exists(recent).Should().BeTrue("another capture may still be using it");
            File.Exists(other).Should().BeTrue("only checked texts are deleted");
        }
        finally
        {
            foreach (var path in new[] { old, recent, other }) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_zipped_file_is_the_same_bytes_zipped(bool remove)
    {
        _choices.Remove = remove;

        Run();
        Run(_ => Zipped);

        string zipped;
        using (var reader = new StreamReader(new GZipStream(File.OpenRead(Zipped), CompressionMode.Decompress)))
            zipped = reader.ReadToEnd();
        zipped.Should().Be(File.ReadAllText(Target)).And.NotContain(": {");
        if (remove) NothingPlantedIn(zipped);
        _shown.Should().HaveCount(2);
        _shown[1].Should().Contain($"  bytes       {new FileInfo(Zipped).Length}\r\n", "the size is that of the file");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_package_holds_the_same_bytes(bool remove)
    {
        _choices.Remove = remove;
        var package = Path.Combine(_folder, "out" + ProjectFileName.Extension);

        Run();
        Run(_ => package);

        CapturePackage.IsPackage(package).Should().BeTrue();
        CanonicalJson.ReadText(package).Should().Be(File.ReadAllText(Target));
        if (remove) NothingPlantedIn(CanonicalJson.ReadText(package));
        DocumentCaptureValidator.ValidateFile(package).Should().BeEmpty();
        Directory.GetFiles(_temporary).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_is_written_is_the_text_that_was_checked(bool zipped)
    {
        _choices.Remove = false;
        var capture = Project();
        _capture = () => capture;
        var path = zipped ? Zipped : Target;

        Run(_ =>
        {
            capture.Nodes["info"].Members["Late"] = ValueNode.FromRef("nowhere");
            return path;
        });

        CanonicalJson.Serialize(DocumentCaptureFile.Read(path)).Should().Be(CanonicalJson.Serialize(Project()));
    }

    /// <summary>The first 100 bytes of a database, with an application id. <c>sRvt.Index.Tests</c> uses a real index.</summary>
    private string PutBeside(string capture, string applicationId)
    {
        Directory.CreateDirectory(_folder);
        var header = new byte[100];
        System.Text.Encoding.ASCII.GetBytes("SQLite format 3\0").CopyTo(header, 0);
        System.Text.Encoding.ASCII.GetBytes(applicationId).CopyTo(header, 68);
        File.WriteAllBytes(capture + ".index.sqlite", header);
        return capture + ".index.sqlite";
    }

    [Fact]
    public void The_index_of_an_earlier_capture_is_deleted()
    {
        PutBeside(Zipped, "sRvt");

        Run(_ => Zipped);

        Directory.GetFiles(_folder).Should().Equal(Zipped);
        Shown.Should().StartWith("Captured");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_index_that_cannot_be_deleted_stops_the_save(bool remove)
    {
        _choices.Remove = remove;
        var index = PutBeside(Target, "sRvt");
        File.WriteAllText(Target, "earlier");

        using (new FileStream(index, FileMode.Open, FileAccess.Read, FileShare.Read))
            Run();

        File.ReadAllText(Target).Should().Be("earlier");
        Shown.Should().StartWith("Nothing was written").And.Contain("could not be deleted").And.NotContain(_folder);
        NothingPlantedIn(Shown);
    }

    [Theory]
    [InlineData("\0\0\0\0")]
    [InlineData("GPKG")]
    [InlineData(null)]
    public void A_file_that_is_not_an_index_is_never_deleted(string? applicationId)
    {
        var other = PutBeside(Target, applicationId ?? "sRvt");
        if (applicationId is null) File.WriteAllText(other, "notes");
        var before = File.ReadAllBytes(other);

        Run();

        File.ReadAllBytes(other).Should().Equal(before);
        File.Exists(Target).Should().BeFalse();
        Shown.Should().StartWith("Nothing was written").And.Contain("not deleted");
    }

    // 1 is a package, 2 is readable, 3 is all files.
    [Theory]
    [InlineData("Tower.project.json.gz", 1, "Tower.project.zip")]
    [InlineData("Tower.project.json.gz", 2, "Tower.project.json")]
    [InlineData("Tower.project.json", 1, "Tower.project.zip")]
    [InlineData("Tower.project.json", 2, "Tower.project.json")]
    [InlineData("Tower v1.2", 1, "Tower v1.2.zip")]
    [InlineData("Tower v1.2", 2, "Tower v1.2.json")]
    [InlineData("Tower.GZ", 1, "Tower.zip")]
    [InlineData("Tower.project.zip", 1, "Tower.project.zip")]
    [InlineData("Tower.project.zip", 2, "Tower.project.json")]
    [InlineData("Tower.project.json.gz", 3, "Tower.project.json.gz")]
    [InlineData("Tower.txt", 3, "Tower.txt")]
    public void The_chosen_type_decides_what_the_name_ends_in(string typed, int type, string expected)
    {
        ProjectFileName.For(Path.Combine(_folder, typed), type).Should().Be(Path.Combine(_folder, expected));
        ProjectFileName.Filter.Split('|').Where((_, i) => i % 2 == 1).Should().Equal("*.zip", "*.json", "*.*");
    }

    [Theory]
    [InlineData("a/b:c", "a_b_c")]
    [InlineData("", "project")]
    [InlineData(null, "project")]
    public void Without_the_removal_the_suggested_name_is_one_a_file_can_have(string? source, string expected)
    {
        _choices.Remove = false;
        _capture = () => { var capture = Project(); capture.Source = source; return capture; };

        Run(_ => null);

        _suggested.Should().Equal(expected);
    }

    [Fact]
    public void Cancelling_the_choices_reads_nothing_and_says_nothing()
    {
        Run(choose: () => null);

        _reads.Should().Be(0);
        _shown.Should().BeEmpty();
        _suggested.Should().BeEmpty();
        NothingWritten();
    }

    [Fact]
    public void Cancelling_the_save_writes_nothing_and_says_nothing()
    {
        Run(_ => null);

        _shown.Should().BeEmpty();
        NothingWritten();
    }

    [Fact]
    public void Removing_nothing_at_all_is_refused_before_reading()
    {
        _choices.Categories.Clear();

        Run();

        _reads.Should().Be(0);
        NothingWritten();
        Shown.Should().Contain("Nothing was captured");
    }

    [Fact]
    public void When_the_redaction_fails_nothing_is_written_and_the_error_has_no_message()
    {
        // The redactor refuses a category it does not know, and quotes it.
        _choices.Categories.Add(Client);

        Run();

        NothingWritten();
        _suggested.Should().BeEmpty();
        Shown.Should().Contain("Capture failed").And.Contain("Redact");
        NothingPlantedIn(Shown);
    }

    [Fact]
    public void When_reading_fails_the_error_has_its_types_and_stack_but_no_message()
    {
        _capture = () => throw new InvalidOperationException(Client, new IOException(ImagePath));

        Run();

        NothingWritten();
        Shown.Should().Contain("System.InvalidOperationException").And.Contain("System.IO.IOException").And.Contain("ProjectCaptureFlow");
        NothingPlantedIn(Shown);
    }

    [Fact]
    public void Without_the_removal_an_error_keeps_its_message()
    {
        _choices.Remove = false;
        _capture = () => throw new InvalidOperationException(Client);

        Run();

        Shown.Should().Contain(Client);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_incomplete_read_is_refused_and_quoted_only_without_the_removal(bool remove)
    {
        _choices.Remove = remove;
        _rootFailures.Add("root " + Client);

        Run();

        NothingWritten();
        _suggested.Should().BeEmpty();
        Shown.Should().Contain("root failures  1").And.Contain("not run, because the capture is incomplete");
        Shown.Contains(Client).Should().Be(!remove);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_capture_the_validator_refuses_is_not_written_and_quoted_only_without_the_removal(bool remove)
    {
        _choices.Remove = remove;
        _capture = () =>
        {
            var capture = Project();
            capture.Nodes["other"].Members["Broken"] = ValueNode.FromRef("Contoso missing");
            return capture;
        };

        Run();

        NothingWritten();
        _suggested.Should().BeEmpty();
        Shown.Should().Contain("validator      1 problem(s)");
        Shown.Contains("Contoso").Should().Be(!remove);
    }

    [Fact]
    public void A_file_that_cannot_be_written_is_reported_without_its_path()
    {
        Directory.CreateDirectory(_folder);
        var taken = Path.Combine(_folder, Model);
        Directory.CreateDirectory(taken);

        Run(_ => taken);

        Shown.Should().Contain("Write failed");
        NothingPlantedIn(Shown);
        Shown.Should().NotContain(_folder);
    }

    [Fact]
    public void A_read_past_the_limit_is_stopped_and_writes_nothing()
    {
        _choices.EveryElement = true;
        _choices.EveryElementLimit = TimeSpan.FromMilliseconds(20);
        var stopped = false;
        new ProjectCaptureFlow(() => _choices,
            (ScopeManifest _, NodeSpool nodes, CancellationToken stop, out List<string> failures) =>
            {
                failures = new List<string>();
                stopped = stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
                stop.ThrowIfCancellationRequested();
                return SpooledCapture.Of(Project(), nodes);
            },
            name => { _suggested.Add(name); return Target; },
            (instruction, content) => _shown.Add(instruction + "\n" + content)).Run();

        stopped.Should().BeTrue();
        _suggested.Should().BeEmpty();
        Shown.Should().Contain("Capture stopped").And.Contain("Reading took longer than");
        NothingWritten();
    }

    [Fact]
    public void Run_says_whether_the_file_was_written()
    {
        Run(ask: _ => null).Should().BeFalse("the person cancelled");
        Run(choose: () => null).Should().BeFalse();
        _rootFailures.Add("elements: failed");
        Run().Should().BeFalse("the capture is incomplete");
        NothingWritten();
    }
}
