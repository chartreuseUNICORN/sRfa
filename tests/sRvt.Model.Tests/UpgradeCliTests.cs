using System;
using System.IO;
using System.IO.Compression;

namespace sRvt.Model.Tests;

/// <summary><c>srvt upgrade</c>: an older capture in, the current version out, and nothing lost or overwritten.</summary>
[Collection(CliCollection.Name)]
public sealed class UpgradeCliTests : IDisposable
{
    private static readonly string Versions = Path.Combine(AppContext.BaseDirectory, "TestData", "ProjectCapture", "Versions");

    private readonly string _directory =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "srvt-upgrade-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string In(string name) => Path.Combine(_directory, name);

    private static void Upgrade(string input, string output)
    {
        var (exit, stdout, stderr) = CliTests.Run("upgrade", input, "-o", output);
        exit.Should().Be(0, stderr);
        stdout.Should().BeEmpty();
        stderr.Should().Contain("wrote " + output);
    }

    private static byte[] Unzipped(string path)
    {
        using var gzip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var bytes = new MemoryStream();
        gzip.CopyTo(bytes);
        return bytes.ToArray();
    }

    [Theory]
    [InlineData("v1.capture.json", "v2.capture.json")]
    [InlineData("v1-geometry.capture.json", "v2-geometry.capture.json")]
    public void A_v1_capture_becomes_its_v2_twin_plain_or_zipped(string v1, string v2)
    {
        var twin = File.ReadAllBytes(Path.Combine(Versions, v2));

        Upgrade(Path.Combine(Versions, v1), In("out.json"));
        Upgrade(Path.Combine(Versions, v1), In("out.json.gz"));
        Upgrade(Path.Combine(Versions, v2), In("again.json"));

        File.ReadAllBytes(In("out.json")).Should().Equal(twin);
        Unzipped(In("out.json.gz")).Should().Equal(twin);
        File.ReadAllBytes(In("again.json")).Should().Equal(twin, "a v2 file is already what upgrade writes");
        CliTests.Run("validate", In("out.json")).Exit.Should().Be(0);
    }

    [Fact]
    public void Fields_this_library_does_not_know_are_kept()
    {
        var text = File.ReadAllText(Path.Combine(Versions, "v1.capture.json"));
        File.WriteAllText(In("later.json"), text.Replace("\"kind\": \"project\",", "\"kind\": \"project\",\n  \"later\": {\"b\": 1.50, \"a\": [ ]},"));

        Upgrade(In("later.json"), In("out.json"));

        File.ReadAllText(In("out.json")).Should().Contain("\n\"later\":{\"a\":[],\"b\":1.50},\n");
    }

    [Fact]
    public void Its_input_and_options_are_refused_and_nothing_is_written()
    {
        var input = In("in.json");
        File.Copy(Path.Combine(Versions, "v1.capture.json"), input);

        foreach (var arguments in new string[][]
                 {
                     [], [input], [input, "-o", input], [input, "-o", In("out.json"), "--layout", "lines"],
                     [input, "-o", In("out.json"), "--geometry", "none"]
                 })
        {
            CliTests.Run(["upgrade", .. arguments]).Exit.Should().Be(2, string.Join(" ", arguments));
        }

        Directory.GetFiles(_directory).Should().Equal(input);
    }

    [Fact]
    public void What_does_not_validate_is_not_upgraded()
    {
        var text = File.ReadAllText(Path.Combine(Versions, "v1.capture.json"));
        File.WriteAllText(In("bad.json"), text.Replace("\"ref\": \"11111111-2222-4333-8444-555555555555-00000002\"", "\"ref\": \"nowhere\""));

        var (exit, _, stderr) = CliTests.Run("upgrade", In("bad.json"), "-o", In("out.json"));

        exit.Should().Be(3);
        stderr.Should().Contain("so it was not upgraded");
        File.Exists(In("out.json")).Should().BeFalse();
    }

    [Fact]
    public void A_family_file_is_refused()
    {
        File.WriteAllText(In("family.json"), "{\"schemaVersion\": 1}");

        var (exit, _, stderr) = CliTests.Run("upgrade", In("family.json"), "-o", In("out.json"));

        exit.Should().Be(3);
        stderr.Should().Contain("upgrade works on project captures only");
    }
}
