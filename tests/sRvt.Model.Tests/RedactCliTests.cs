using System;
using System.IO;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary><c>srvt redact</c>, run in-process as <see cref="CliTests"/> runs the other verbs.</summary>
[Collection(CliCollection.Name)]
public sealed class RedactCliTests : IDisposable
{
    private const string Client = "Contoso Holdings";
    private const string Author = "Ada Example";

    private readonly string _directory =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "srvt-redact-" + Guid.NewGuid().ToString("N"))).FullName;

    private string Input => Path.Combine(_directory, "in.json");

    private string Output => Path.Combine(_directory, "out.json");

    public RedactCliTests() => DocumentCaptureFile.Write(Capture(), Input);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static DocumentCapture Capture() => new()
    {
        Source = @"C:\jobs\tower.rvt",
        Nodes =
        {
            ["info"] = new Node
            {
                Class = "Autodesk.Revit.DB.ProjectInfo",
                Members = { ["ClientName"] = ValueNode.FromString(Client), ["Author"] = ValueNode.FromString(Author) }
            }
        }
    };

    [Fact]
    public void Redact_writes_a_valid_copy_and_prints_no_removed_value()
    {
        var before = File.ReadAllBytes(Input);

        var (exit, stdout, stderr) = CliTests.Run("redact", Input, "-o", Output);

        exit.Should().Be(0, stderr);
        stdout.Should().BeEmpty();
        stderr.Should().Be(string.Join(Environment.NewLine,
            $"wrote {Output}", "redacted: client, location, organization, path, person, project", ""));
        File.ReadAllText(Output).Should().NotContain(Client).And.NotContain(Author).And.NotContain("tower");
        File.ReadAllBytes(Input).Should().Equal(before);
        CliTests.Run("validate", Output).Exit.Should().Be(0);
    }

    [Fact]
    public void Redacting_the_output_again_gives_identical_bytes()
    {
        var again = Path.Combine(_directory, "again.json");
        CliTests.Run("redact", Input, "-o", Output).Exit.Should().Be(0);

        CliTests.Run("redact", Output, "-o", again).Exit.Should().Be(0);

        File.ReadAllBytes(again).Should().Equal(File.ReadAllBytes(Output));
    }

    [Fact]
    public void Only_limits_the_categories()
    {
        var (exit, _, stderr) = CliTests.Run("redact", "--only", "client, path", Input, "-o", Output);

        exit.Should().Be(0, stderr);
        stderr.Should().Contain("redacted: client, path");
        File.ReadAllText(Output).Should().NotContain(Client).And.Contain(Author);
    }

    [Theory]
    [InlineData("clients")]
    [InlineData("client,")]
    [InlineData("")]
    public void An_unknown_category_is_a_usage_error(string categories)
    {
        var (exit, _, stderr) = CliTests.Run("redact", Input, "-o", Output, "--only", categories);

        exit.Should().Be(2);
        stderr.Should().Contain("the categories are client, location");
        File.Exists(Output).Should().BeFalse();
    }

    [Fact]
    public void Missing_or_mistaken_arguments_are_usage_errors()
    {
        CliTests.Run("redact").Exit.Should().Be(2);
        CliTests.Run("redact", Input).Stderr.Should().Contain("needs -o");
        CliTests.Run("redact", Input).Exit.Should().Be(2);
        CliTests.Run("redact", Input, "-o").Exit.Should().Be(2);
        CliTests.Run("redact", Input, "-o", Output, "--only").Exit.Should().Be(2);
        CliTests.Run("redact", Input, "-o", Output, "--onyl", "client").Stderr.Should().Contain("unknown option '--onyl'");
        CliTests.Run("redact", Input, "-o", Output, "extra").Exit.Should().Be(2);
        File.Exists(Output).Should().BeFalse();
    }

    [Fact]
    public void The_input_is_never_overwritten()
    {
        var before = File.ReadAllBytes(Input);
        var spelledAnotherWay = Path.Combine(_directory, "..", Path.GetFileName(_directory), "IN.json");

        var (exit, _, stderr) = CliTests.Run("redact", Input, "-o", spelledAnotherWay);

        exit.Should().Be(2);
        stderr.Should().Contain("does not overwrite its input");
        File.ReadAllBytes(Input).Should().Equal(before);
    }

    /// <summary>
    /// The copy is written beside the output and moved over it, never into it: whoever has the old
    /// output open keeps reading the old one. Windows refuses the move meanwhile; other systems do not.
    /// </summary>
    [Fact]
    public void The_output_is_replaced_whole()
    {
        File.WriteAllText(Output, "old");
        using (var old = new FileStream(Output, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(old))
        {
            CliTests.Run("redact", Input, "-o", Output);
            reader.ReadToEnd().Should().Be("old");
        }

        CliTests.Run("redact", Input, "-o", Output).Exit.Should().Be(0);
        CliTests.Run("validate", Output).Exit.Should().Be(0);
        Directory.GetFiles(_directory).Should().BeEquivalentTo(Input, Output);
    }

    [Fact]
    public void A_failed_write_leaves_nothing_behind()
    {
        Directory.CreateDirectory(Output);

        CliTests.Run("redact", Input, "-o", Output).Exit.Should().Be(3);

        Directory.GetFiles(_directory).Should().Equal(Input);
    }

    /// <summary>The file it is written to first must not need a longer name than the output has.</summary>
    [Theory]
    [InlineData(230)]
    [InlineData(250)]
    public void A_long_output_name_works(int length)
    {
        var output = Path.Combine(_directory, new string('a', length - 5) + ".json");

        var (exit, _, stderr) = CliTests.Run("redact", Input, "-o", output);

        exit.Should().Be(0, stderr);
        Directory.GetFiles(_directory).Should().BeEquivalentTo(Input, output);
    }

    /// <summary>On Windows <c>out.json:s</c> is a hidden stream of out.json, which no one would find or send.</summary>
    [Theory]
    [InlineData("out.json:s")]
    [InlineData("in.json::$DATA")]
    public void An_alternate_data_stream_is_refused(string name)
    {
        if (!OperatingSystem.IsWindows()) return; // an ordinary file name elsewhere

        var before = File.ReadAllBytes(Input);

        var (exit, _, stderr) = CliTests.Run("redact", Input, "-o", Path.Combine(_directory, name));

        exit.Should().Be(2);
        stderr.Should().Contain("data stream");
        Directory.GetFiles(_directory).Should().Equal(Input);
        File.ReadAllBytes(Input).Should().Equal(before);
    }

    [Fact]
    public void A_family_file_is_refused()
    {
        var family = Path.Combine(AppContext.BaseDirectory, "TestData", "FamRef", "small.famref.json");

        var (exit, _, stderr) = CliTests.Run("redact", family, "-o", Output);

        exit.Should().Be(3);
        stderr.Should().Contain("project captures only");
        File.Exists(Output).Should().BeFalse();
    }

    [Fact]
    public void A_capture_that_does_not_validate_is_refused()
    {
        var capture = Capture();
        capture.SchemaVersion = 99;
        File.WriteAllText(Input, CanonicalJson.Serialize(capture));

        var (exit, _, stderr) = CliTests.Run("redact", Input, "-o", Output);

        exit.Should().Be(3);
        stderr.Should().Contain("1 validation problem(s)");
        File.Exists(Output).Should().BeFalse();
    }

    [Fact]
    public void A_missing_input_is_an_input_error()
    {
        var (exit, _, stderr) = CliTests.Run("redact", "no-such-file.json", "-o", Output);

        exit.Should().Be(3);
        stderr.Should().Contain("No such file");
    }
}
