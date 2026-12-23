using System;
using System.IO;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary><c>srvt fetch</c>: nodes with their dependency chain written as a capture of their own.</summary>
[Collection(CliCollection.Name)]
public sealed class FetchCliTests : IDisposable
{
    private readonly string _directory =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "srvt-fetch-" + Guid.NewGuid().ToString("N"))).FullName;

    private readonly string _input;

    public FetchCliTests()
    {
        _input = In("model.project.json.gz");
        DocumentCaptureFile.Save(SampleCapture.Populated(), _input);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string In(string name) => Path.Combine(_directory, name);

    [Fact]
    public void A_node_and_what_it_uses_are_written_as_a_valid_capture_that_says_it_is_a_slice()
    {
        var (exit, stdout, stderr) = CliTests.Run("fetch", _input, SampleCapture.WallId, "-o", In("wall.project.json"), "--depth", "0");

        exit.Should().Be(0, stderr);
        stdout.Should().BeEmpty();
        stderr.Should().Contain($"wrote {In("wall.project.json")}: 1 full node(s), 2 stub(s), 1 shape(s)");
        CliTests.Run("validate", In("wall.project.json")).Exit.Should().Be(0);

        var result = DocumentCaptureFile.Read(In("wall.project.json"));
        result.Scope!.Selection!.UniqueIds.Should().Equal(SampleCapture.WallId);
        result.Nodes[SampleCapture.TypeId].Stub.Should().BeTrue();
        result.Warnings[^1].Should().StartWith($"fetched: {SampleCapture.WallId}; direction uses; depth 0; limit 1000; from a capture of sha256 ");
        Directory.GetFiles(_directory, "sRvt-*").Should().BeEmpty("the unzipped copy of the input goes away");
    }

    [Fact]
    public void Keys_come_from_a_file_or_standard_input_and_used_by_follows_references_in()
    {
        File.WriteAllText(In("keys.txt"), SampleCapture.TypeId + "\n\n");

        CliTests.Run("fetch", _input, "--keys", In("keys.txt"), "-o", In("a.project.json"), "--direction", "usedby", "--depth", "1").Exit.Should().Be(0);

        var original = Console.In;
        Console.SetIn(new StringReader(SampleCapture.TypeId + "\n"));
        try
        {
            CliTests.Run("fetch", _input, "--keys", "-", "-o", In("b.project.json"), "--direction", "usedby", "--depth", "1").Exit.Should().Be(0);
        }
        finally
        {
            Console.SetIn(original);
        }

        DocumentCaptureFile.Read(In("a.project.json")).Scope!.Selection!.UniqueIds.Should().Equal(SampleCapture.TypeId, SampleCapture.WallId);
        File.ReadAllText(In("b.project.json")).Should().Be(File.ReadAllText(In("a.project.json")));
    }

    [Fact]
    public void The_limit_and_a_class_to_stop_at_are_said_in_the_result()
    {
        var (exit, _, stderr) = CliTests.Run("fetch", _input, SampleCapture.WallId, "-o", In("out.project.json"), "--limit", "1",
            "--stop", "Autodesk.Revit.DB.Level");

        exit.Should().Be(0, stderr);
        stderr.Should().Contain("fetch: the limit of 1 full nodes cut the result at depth 1");
        DocumentCaptureFile.Read(In("out.project.json")).Warnings.Should()
            .Contain(w => w.Contains("; limit 1; stop at Autodesk.Revit.DB.Level;", StringComparison.Ordinal));
    }

    [Fact]
    public void A_slice_of_a_cut_slice_states_only_its_own_cut_and_that_its_source_was_a_slice()
    {
        var (exit, _, stderr) = CliTests.Run("fetch", _input, SampleCapture.WallId, "-o", In("cut.project.json"), "--limit", "1");
        exit.Should().Be(0, stderr);
        stderr.Should().Contain("fetch: the limit of 1 full nodes cut the result");

        (exit, _, stderr) = CliTests.Run("fetch", In("cut.project.json"), SampleCapture.WallId, "-o", In("again.project.json"), "--depth", "0");

        exit.Should().Be(0, stderr);
        stderr.Should().NotContain("fetch: the limit", "the new slice was not cut, and says only what it did");
        var again = DocumentCaptureFile.Read(In("again.project.json"));
        again.Warnings.Should().NotContain(w => w.StartsWith("fetch", StringComparison.Ordinal) && !w.Contains("from a fetched slice"));
        again.Warnings.Should().ContainSingle(w => w.StartsWith("fetched:", StringComparison.Ordinal))
            .Which.Should().EndWith("; from a fetched slice of sha256 " + Sha256(In("cut.project.json")) + ".");
        again.Scope!.Fetched.Should().BeEquivalentTo(new FetchRecord { Direction = "uses", Depth = 0, Limit = 1000, SourceSha256 = Sha256(In("cut.project.json")), FromSlice = true });
    }

    [Fact]
    public void Validate_warns_of_a_file_that_looks_like_a_slice_and_does_not_say_so()
    {
        CliTests.Run("fetch", _input, SampleCapture.WallId, "-o", In("wall.project.json"), "--depth", "0").Exit.Should().Be(0);
        var slice = DocumentCaptureFile.Read(In("wall.project.json"));
        slice.Scope!.Fetched.Should().NotBeNull();

        // A hand deletes both what the fetch wrote: the record and the warning.
        slice.Scope.Fetched = null;
        slice.Warnings.RemoveAll(w => w.StartsWith("fetched:", StringComparison.Ordinal));
        DocumentCaptureFile.Save(slice, In("edited.project.json"));

        var (exit, stdout, stderr) = CliTests.Run("validate", In("edited.project.json"));
        exit.Should().Be(0, "a warning is no problem");
        stdout.Should().Be($"{In("edited.project.json")}: ok" + Environment.NewLine);
        stderr.Should().Contain("warning: 2 of the 3 nodes are stubs outside scope.selection, as in a fetched slice, and scope.fetched is not there");

        CliTests.Run("validate", In("wall.project.json")).Stderr.Should().NotContain("warning:");
    }

    private static string Sha256(string path)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var file = CanonicalJson.OpenRead(path);
        return string.Concat(sha.ComputeHash(file).Select(b => b.ToString("x2")));
    }

    [Fact]
    public void A_key_that_is_not_a_node_is_an_input_error_and_nothing_is_written()
    {
        var (exit, _, stderr) = CliTests.Run("fetch", _input, "nope", "-o", In("out.project.json"));

        exit.Should().Be(3);
        stderr.Should().Contain($"'nope' is not a node of {_input}.");
        File.Exists(In("out.project.json")).Should().BeFalse();
    }

    [Theory]
    [InlineData("needs -o", "fetch", "{input}", "k")]
    [InlineData("needs a key", "fetch", "{input}", "-o", "{out}")]
    [InlineData("does not overwrite its input", "fetch", "{input}", "k", "-o", "{input}")]
    [InlineData("--depth is 'x'", "fetch", "{input}", "k", "-o", "{out}", "--depth", "x")]
    [InlineData("--direction is 'in'", "fetch", "{input}", "k", "-o", "{out}", "--direction", "in")]
    [InlineData("--limit is '0'", "fetch", "{input}", "k", "-o", "{out}", "--limit", "0")]
    [InlineData("unknown option '--deep'", "fetch", "{input}", "k", "-o", "{out}", "--deep", "1")]
    [InlineData("--stop needs a value", "fetch", "{input}", "k", "-o", "{out}", "--stop")]
    [InlineData("fetch needs a capture", "fetch")]
    public void Mistaken_arguments_are_usage_errors(string message, params string[] args)
    {
        var (exit, _, stderr) = CliTests.Run(args.Select(a => a.Replace("{input}", _input).Replace("{out}", In("out.project.json"))).ToArray());

        exit.Should().Be(2);
        stderr.Should().Contain(message);
        File.Exists(In("out.project.json")).Should().BeFalse();
    }
}
