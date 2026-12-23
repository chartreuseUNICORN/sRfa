using System;
using System.IO;
using System.IO.Compression;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary><c>srvt convert</c>, and that everything reads the zipped form without indentation.</summary>
[Collection(CliCollection.Name)]
public sealed class ConvertCliTests : IDisposable
{
    private readonly string _directory =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "srvt-convert-" + Guid.NewGuid().ToString("N"))).FullName;

    private string Plain => In("in.json");

    private string Zipped => In("out.json.gz");

    public ConvertCliTests() => DocumentCaptureFile.Write(SampleCapture.Populated(), Plain);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string In(string name) => Path.Combine(_directory, name);

    private static void Convert(params string[] arguments)
    {
        var (exit, stdout, stderr) = CliTests.Run(["convert", .. arguments]);
        exit.Should().Be(0, stderr);
        stdout.Should().BeEmpty();
    }

    private static byte[] Unzipped(string path)
    {
        using var gzip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var bytes = new MemoryStream();
        gzip.CopyTo(bytes);
        return bytes.ToArray();
    }

    [Fact]
    public void There_and_back_gives_the_bytes_of_the_plain_writer()
    {
        Convert(Plain, "-o", Zipped);
        Unzipped(Zipped).Should().Equal(File.ReadAllBytes(Plain), "zipped is the same lines, zipped");

        Convert(Zipped, "-o", In("back.json"));
        File.ReadAllBytes(In("back.json")).Should().Equal(File.ReadAllBytes(Plain));
        File.ReadAllText(In("back.json")).Should().Contain("\"spec\":\"autodesk.spec.aec:length-2.0.0\"");
        Directory.GetFiles(_directory).Should().HaveCount(3, "nothing half-written is left");
    }

    [Fact]
    public void To_a_package_and_back_gives_the_bytes_of_the_plain_writer()
    {
        Convert(Plain, "-o", In("out.zip"));
        CapturePackage.IsPackage(In("out.zip")).Should().BeTrue();
        foreach (var verb in new[] { "validate", "show", "coverage" })
            CliTests.Run(verb, In("out.zip")).Stdout.Replace(In("out.zip"), Plain).Should().Be(CliTests.Run(verb, Plain).Stdout);

        Convert(In("out.zip"), "-o", In("back.json"));
        File.ReadAllBytes(In("back.json")).Should().Equal(File.ReadAllBytes(Plain));

        var (exit, _, stderr) = CliTests.Run("convert", Plain, "-o", In("no.zip"), "--layout", "indented");
        exit.Should().Be(2);
        stderr.Should().Contain("always in the lines layout");
        Directory.GetFiles(_directory).Should().HaveCount(3);
    }

    [Fact]
    public void A_compact_file_that_is_not_zipped_becomes_readable()
    {
        File.WriteAllBytes(In("compact.json"), CanonicalJson.Compact(File.ReadAllBytes(Plain)));

        Convert(In("compact.json"), "-o", In("back.json"));

        File.ReadAllBytes(In("back.json")).Should().Equal(File.ReadAllBytes(Plain));
    }

    [Fact]
    public void The_compact_form_reads_validates_compares_and_redacts_as_the_plain_one()
    {
        Convert(Plain, "-o", Zipped);

        DocumentCaptureComparer.Instance.Equals(DocumentCaptureFile.Read(Zipped), DocumentCaptureFile.Read(Plain)).Should().BeTrue();
        foreach (var verb in new[] { "validate", "show", "coverage" })
        {
            var (exit, stdout, stderr) = CliTests.Run(verb, Zipped);
            exit.Should().Be(0, stderr);
            stdout.Replace(Zipped, Plain).Should().Be(CliTests.Run(verb, Plain).Stdout);
        }

        CliTests.Run("redact", Plain, "-o", In("a.json")).Exit.Should().Be(0);
        CliTests.Run("redact", Zipped, "-o", In("b.json")).Exit.Should().Be(0);
        File.ReadAllBytes(In("b.json")).Should().Equal(File.ReadAllBytes(In("a.json")));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("summary")]
    public void Geometry_is_left_out_on_request_and_the_file_says_so(string level)
    {
        var (exit, _, stderr) = CliTests.Run("convert", Plain, "-o", Zipped, "--geometry", level);

        exit.Should().Be(0, stderr);
        stderr.Should().Contain($"geometry: reduced from 'full' to '{level}'");
        DocumentCaptureFile.Read(Zipped).Scope!.Geometry.Should().Be(level);
        CliTests.Run("validate", Zipped).Exit.Should().Be(0);
        CliTests.Run("convert", Zipped, "-o", In("up.json"), "--geometry", "full").Exit.Should().Be(3);
        File.Exists(In("up.json")).Should().BeFalse();
    }

    [Fact]
    public void The_level_the_file_has_changes_nothing()
    {
        Convert(Plain, "-o", In("same.json"), "--geometry", "full");

        File.ReadAllBytes(In("same.json")).Should().Equal(File.ReadAllBytes(Plain));
    }

    /// <summary>Everything a rewrite could change: unknown fields, their order, numbers, escapes, empty lists and text like JSON.</summary>
    private const string Unusual =
        "\"zLater\": {\"b\": [1.50, 1E+2, -0, 12345678901234567890123], \"a\": {}, \"c\": [ ], \"d\": \"\\u00e9\\/ {[,:]} \\\"\\\\\"},\n ";

    /// <summary>An unknown member is kept: sorted and escaped as everything else, its numbers as they were written.</summary>
    [Fact]
    public void Unknown_fields_are_kept_with_their_numbers()
    {
        var text = File.ReadAllText(Plain);
        File.WriteAllText(In("other.json"), "{" + Unusual + text.TrimStart()[1..]);

        Convert(In("other.json"), "-o", Zipped);
        Convert(Zipped, "-o", In("back.json"));
        Convert(In("back.json"), "-o", In("again.json.gz"), "--geometry", "full");

        var expected = text[..^3] + ",\n\"zLater\":{\"a\":{},\"b\":[1.50,1E+2,-0,12345678901234567890123],\"c\":[],\"d\":\"é/ {[,:]} \\\"\\\\\"}\n}\n";
        System.Text.Encoding.UTF8.GetString(Unzipped(Zipped)).Should().Be(expected);
        System.Text.Encoding.UTF8.GetString(Unzipped(In("again.json.gz"))).Should().Be(expected);
        File.ReadAllText(In("back.json")).Should().Be(expected);
    }

    [Fact]
    public void Lines_to_indented_and_back_gives_the_same_bytes()
    {
        Convert(Plain, "-o", In("indented.json"), "--layout", "indented");
        Convert(In("indented.json"), "-o", In("lines.json"), "--layout", "lines");
        Convert(In("indented.json"), "-o", In("default.json"));

        var indented = File.ReadAllText(In("indented.json"));
        indented.Should().StartWith("{\n  \"capturedUtc\": ").And.Contain("\n  \"schemaVersion\": 2,\n").And.EndWith("\n}\n");
        CanonicalJson.Compact(File.ReadAllBytes(In("indented.json"))).Should().Equal(CanonicalJson.Compact(File.ReadAllBytes(Plain)));
        File.ReadAllBytes(In("lines.json")).Should().Equal(File.ReadAllBytes(Plain));
        File.ReadAllBytes(In("default.json")).Should().Equal(File.ReadAllBytes(Plain));
    }

    [Fact]
    public void Unknown_fields_that_go_with_a_shape_are_reported()
    {
        var text = File.ReadAllText(Plain);
        text.Should().Contain("\"solids\":[");
        File.WriteAllText(In("other.json"), text.Replace("\"solids\":[", "\"mesh2\":1,\"solids\":["));

        var (exit, _, stderr) = CliTests.Run("convert", In("other.json"), "-o", Zipped, "--geometry", "summary");

        exit.Should().Be(0, stderr);
        stderr.Should().Contain("does not know were left out").And.Contain("mesh2");
    }

    /// <summary>Otherwise the byte would become U+FFFD, and the copy would be valid and wrong.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Text_that_is_not_utf8_is_refused_by_every_verb(bool mark, bool zip)
    {
        var bad = In(zip ? "bad.json.gz" : "bad.json");
        byte[] json = [.. mark ? new byte[] { 0xEF, 0xBB, 0xBF } : [], (byte)'{', .. "\"zLater\": \""u8, 0xE9, .. "\","u8, .. File.ReadAllBytes(Plain)[1..]];
        using (var file = File.Create(bad))
        using (Stream content = zip ? new GZipStream(file, CompressionLevel.Fastest) : file)
            content.Write(json);

        foreach (var arguments in new string[][]
                 {
                     ["validate", bad], ["show", bad], ["coverage", bad], ["convert", bad, "-o", In("out.json")], ["redact", bad, "-o", In("out.json")]
                 })
        {
            var (exit, _, stderr) = CliTests.Run(arguments);
            exit.Should().Be(3, arguments[0]);
            stderr.Should().Contain("not valid UTF-8");
        }

        File.Exists(In("out.json")).Should().BeFalse();
    }

    [Fact]
    public void Wrong_arguments_are_refused_and_write_nothing()
    {
        foreach (var arguments in new string[][]
                 {
                     [], [Plain], [Plain, "-o"], [Plain, "-o", Plain], [Plain, "-o", Zipped, "-o", Zipped], [Plain, Plain, "-o", Zipped],
                     [Plain, "-o", Zipped, "--geometry"], [Plain, "-o", Zipped, "--geometry", "some"], [Plain, "-o", Zipped, "--fast"],
            [Plain, "-o", Zipped, "--layout"], [Plain, "-o", Zipped, "--layout", "compact"], [Plain, "-o", Zipped, "--layout", "lines", "--layout", "lines"]
                 })
        {
            CliTests.Run(["convert", .. arguments]).Exit.Should().Be(2, string.Join(" ", arguments));
        }

        Directory.GetFiles(_directory).Should().Equal(Plain);
    }

    [Fact]
    public void What_does_not_validate_is_not_converted()
    {
        var text = File.ReadAllText(Plain);
        text.Should().Contain($"\"{SampleCapture.LevelId}\":{{");
        File.WriteAllText(In("bad.json"), text.Replace($"\"{SampleCapture.LevelId}\":{{", "\"moved\":{"));

        var (exit, _, stderr) = CliTests.Run("convert", In("bad.json"), "-o", Zipped);

        exit.Should().Be(3);
        stderr.Should().Contain("so it was not converted");
        File.Exists(Zipped).Should().BeFalse();
    }
}
