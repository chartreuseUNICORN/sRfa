using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>Compressed files, and what a failed write leaves behind.</summary>
public class CanonicalJsonGzipTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "sRvtTests", Guid.NewGuid().ToString("N"));

    public CanonicalJsonGzipTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort, as in CanonicalJsonFileTests.
        }

        GC.SuppressFinalize(this);
    }

    private string PathFor(string name) => Path.Combine(_root, name);

    private static byte[] Decompress(string path)
    {
        using var gzip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var plain = new MemoryStream();
        gzip.CopyTo(plain);
        return plain.ToArray();
    }

    private static DocumentCapture Unserializable()
    {
        var cycle = ValueNode.FromList([], ordered: true);
        cycle.Items!.Add(cycle);
        var capture = SampleCapture.Populated();
        capture.Nodes["zzz"] = new Node { Members = { ["m"] = cycle } };
        return capture;
    }

    [Theory]
    [InlineData("capture.json.gz")]
    [InlineData("CAPTURE.JSON.GZ")]
    public void A_gz_path_holds_exactly_the_plain_file_compressed(string name)
    {
        CanonicalJson.WriteFile(SampleCapture.Populated(), PathFor("capture.json"));
        CanonicalJson.WriteFile(SampleCapture.Populated(), PathFor(name));

        File.ReadAllBytes(PathFor(name)).Take(2).Should().Equal((byte)0x1F, (byte)0x8B);
        Decompress(PathFor(name)).Should().Equal(File.ReadAllBytes(PathFor("capture.json")));
    }

    [Fact]
    public void The_compressed_bytes_repeat_and_the_header_names_no_time_or_file()
    {
        CanonicalJson.WriteFile(SampleCapture.Populated(), PathFor("first.json.gz"));
        CanonicalJson.WriteFile(SampleCapture.Populated(), PathFor("second.json.gz"));

        var bytes = File.ReadAllBytes(PathFor("first.json.gz"));
        File.ReadAllBytes(PathFor("second.json.gz")).Should().Equal(bytes);
        bytes[3].Should().Be(0, "no optional header field, the file name among them");
        bytes.Skip(4).Take(4).Should().OnlyContain(b => b == 0, "the modification time is not recorded");
    }

    [Fact]
    public void Gzip_is_recognized_by_content_not_by_name()
    {
        var text = CanonicalJson.Serialize(SampleCapture.Populated());
        CanonicalJson.WriteFile(SampleCapture.Populated(), PathFor("compressed.json.gz"));
        File.Move(PathFor("compressed.json.gz"), PathFor("compressed.json"));

        CanonicalJson.ReadText(PathFor("compressed.json")).Should().Be(text);
        DocumentCaptureComparer.Instance
            .Equals(CanonicalJson.ReadFile<DocumentCapture>(PathFor("compressed.json")), SampleCapture.Populated())
            .Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("\u001f")]
    [InlineData("{}\n")]
    public void A_gz_file_that_is_not_gzip_is_refused(string text)
    {
        File.WriteAllText(PathFor("not.json.GZ"), text);

        var act = () => CanonicalJson.ReadText(PathFor("not.json.GZ"));

        act.Should().Throw<IOException>().WithMessage("*named .gz but is not gzip*not.json.GZ");
    }

    private static byte[] Gzip(string text)
    {
        // Written out, because .NET 9 and 10 write nothing at all for no data.
        if (text.Length == 0)
            return [0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0];

        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal))
            gzip.Write(Encoding.UTF8.GetBytes(text));
        return compressed.ToArray();
    }

    /// <summary>
    /// On net48 the second case used to come back as "[1,2,3": the framework stops after the first
    /// member, and both members state the same length.
    /// </summary>
    [Theory]
    [InlineData("{\"a\":", "1}")]
    [InlineData("[1,2,3", ",4,5] ")]
    [InlineData("1", "1")]
    [InlineData("", "{}")]
    [InlineData("{}", "")]
    public void Joined_gzip_members_are_refused_with_their_own_message(string first, string second)
    {
        // Short, and with incompressible text long enough for each member to outlast a read buffer.
        var padding = string.Concat(Enumerable.Range(0, 20_000).Select(i => Guid.NewGuid().ToString("N")));
        foreach (var (a, b) in new[] { (first, second), (first + padding, second), (first, second + padding), (first + padding, second + padding) })
        {
            File.WriteAllBytes(PathFor("joined.gz"), [.. Gzip(a), .. Gzip(b)]);

            var act = () => CanonicalJson.ReadText(PathFor("joined.gz"));

            act.Should().Throw<IOException>().WithMessage("*several gzip members*joined.gz");
        }
    }

    [Fact]
    public void Data_after_the_gzip_member_is_refused()
    {
        File.WriteAllBytes(PathFor("padded.gz"), [.. Gzip("{}"), .. new byte[512]]);

        var act = () => CanonicalJson.ReadText(PathFor("padded.gz"));

        act.Should().Throw<IOException>().WithMessage("*truncated or corrupt*padded.gz");
    }

    /// <summary>Every optional header field, as other tools write them: extra, name, comment, header CRC.</summary>
    [Fact]
    public void A_header_with_optional_fields_is_read()
    {
        var plain = Gzip("{}");
        byte[] fields = [3, 0, 1, 2, 3, (byte)'n', 0, (byte)'c', 0];
        byte[] header = [.. plain[..3], 4 | 8 | 16, .. plain[4..10], .. fields];

        File.WriteAllBytes(PathFor("fields.gz"), [.. header, .. plain[10..]]);
        CanonicalJson.ReadText(PathFor("fields.gz")).Should().Be("{}");

        // The header CRC is the low half of the CRC-32 of the header, which a stored member states.
        header[3] |= 2;
        var crc = GzipCrc(header);
        File.WriteAllBytes(PathFor("fields.gz"), [.. header, crc[0], crc[1], .. plain[10..]]);
        CanonicalJson.ReadText(PathFor("fields.gz")).Should().Be("{}");
    }

    private static byte[] GzipCrc(byte[] data)
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal))
            gzip.Write(data);
        return compressed.ToArray()[^8..^4];
    }

    [Fact]
    public void A_large_gzip_file_round_trips()
    {
        var capture = SampleCapture.Populated();
        capture.Warnings = [.. Enumerable.Range(0, 20_000).Select(_ => Guid.NewGuid().ToString())];

        CanonicalJson.WriteFile(capture, PathFor("large.json.gz"));

        CanonicalJson.ReadText(PathFor("large.json.gz")).Should().Be(CanonicalJson.Serialize(capture));
    }

    [Fact]
    public void A_byte_order_mark_inside_gzip_is_tolerated()
    {
        using (var gzip = new GZipStream(File.Create(PathFor("bom.gz")), CompressionLevel.Optimal))
            gzip.Write([0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}']);

        CanonicalJson.ReadText(PathFor("bom.gz")).Should().Be("{}");
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    public void A_file_too_short_to_tell_is_read_as_text(string text)
    {
        File.WriteAllText(PathFor("short.json"), text);

        // Read as text, so refused as a text cut short, not as a broken gzip file.
        FluentActions.Invoking(() => CanonicalJson.ReadText(PathFor("short.json"))).Should().Throw<JsonException>()
            .WithMessage($"The text ends before its value does, at byte {text.Length}.");
    }

    /// <summary>GZipStream itself returns the data so far and no error for most of these lengths.</summary>
    [Fact]
    public void A_gzip_file_cut_anywhere_is_refused()
    {
        CanonicalJson.WriteFile(SampleCapture.Populated(), PathFor("whole.gz"));
        var whole = File.ReadAllBytes(PathFor("whole.gz"));

        Parallel.For(2, whole.Length, length =>
        {
            var path = PathFor($"{length}.cut.gz");
            File.WriteAllBytes(path, whole[..length]);
            var act = () => CanonicalJson.ReadText(path);
            act.Should().Throw<IOException>($"{length} of {whole.Length} bytes are there")
                .WithMessage("*truncated or corrupt*.cut.gz*");
        });
    }

    [Fact]
    public void A_gzip_file_with_a_changed_byte_is_refused()
    {
        CanonicalJson.WriteFile(SampleCapture.Populated(), PathFor("whole.gz"));
        var whole = File.ReadAllBytes(PathFor("whole.gz"));

        // From the end of the 10-byte header: compressed data, then the CRC and length.
        Parallel.For(10, whole.Length, i =>
        {
            var changed = (byte[])whole.Clone();
            changed[i] ^= 0xFF;
            var path = PathFor($"{i}.changed.gz");
            File.WriteAllBytes(path, changed);
            var act = () => CanonicalJson.ReadText(path);
            act.Should().Throw<IOException>($"byte {i} is wrong").WithMessage("*truncated or corrupt*");
        });
    }

    [Theory]
    [InlineData("capture.json")]
    [InlineData("capture.json.gz")]
    public void A_failed_write_leaves_the_old_file_and_nothing_else(string name)
    {
        CanonicalJson.WriteFile(SampleCapture.Populated(), PathFor(name));
        var before = File.ReadAllBytes(PathFor(name));

        var act = () => CanonicalJson.WriteFile(Unserializable(), PathFor(name));

        act.Should().Throw<JsonException>();
        File.ReadAllBytes(PathFor(name)).Should().Equal(before);
        Directory.GetFileSystemEntries(_root).Should().Equal(PathFor(name));
    }

    [Fact]
    public void A_failed_first_write_leaves_no_file()
    {
        var act = () => CanonicalJson.WriteFile(Unserializable(), PathFor("new.json"));

        act.Should().Throw<JsonException>();
        Directory.GetFileSystemEntries(_root).Should().BeEmpty();
    }

    [Fact]
    public void A_target_that_cannot_be_replaced_is_left_alone_and_the_temporary_file_removed()
    {
        var path = PathFor("held.json");
        File.WriteAllText(path, "old");

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var act = () => CanonicalJson.WriteFile(SampleCapture.Populated(), path);
            act.Should().Throw<Exception>().Which.Should().Match(e => e is IOException || e is UnauthorizedAccessException);
        }

        File.ReadAllText(path).Should().Be("old");
        Directory.GetFileSystemEntries(_root).Should().Equal(path);
    }

    [Theory]
    [InlineData(FileShare.ReadWrite)]
    [InlineData(FileShare.ReadWrite | FileShare.Delete)]
    public void A_target_open_elsewhere_for_shared_writing_is_written(FileShare share)
    {
        var path = PathFor("shared.json");
        File.WriteAllText(path, new string('x', 100_000));

        using (new FileStream(path, FileMode.Open, FileAccess.Read, share))
            CanonicalJson.WriteFile(SampleCapture.Populated(), path);

        File.ReadAllText(path).Should().Be(CanonicalJson.Serialize(SampleCapture.Populated()));
        Directory.GetFileSystemEntries(_root).Should().Equal(path);
    }

    [Fact]
    public void A_file_name_as_long_as_the_file_system_allows_is_written_twice()
    {
        var path = PathFor(new string('n', 250) + ".json");

        CanonicalJson.WriteFile(new DocumentCapture(), path);
        CanonicalJson.WriteFile(SampleCapture.Populated(), path);

        CanonicalJson.ReadText(path).Should().Be(CanonicalJson.Serialize(SampleCapture.Populated()));
        Directory.GetFileSystemEntries(_root).Should().Equal(path);
    }

    /// <summary>
    /// No temporary file can be created: here the folder forbids it, on net48 the path may have no
    /// room for one. The target is then written in place, and still survives a value that cannot
    /// be serialized.
    /// </summary>
    [Theory]
    [InlineData("capture.json")]
    [InlineData("capture.json.gz")]
    public void Without_a_temporary_file_the_target_is_written_in_place(string name)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var path = PathFor(name);
        CanonicalJson.WriteFile(new DocumentCapture(), path);
        var before = File.ReadAllBytes(path);

        var folder = new DirectoryInfo(_root);
        var rule = new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.CreateFiles, AccessControlType.Deny);
        var security = folder.GetAccessControl();
        security.AddAccessRule(rule);
        folder.SetAccessControl(security);
        try
        {
            var create = () => File.WriteAllText(PathFor("other"), "");
            create.Should().Throw<UnauthorizedAccessException>("the folder must really refuse new files");

            var fail = () => CanonicalJson.WriteFile(Unserializable(), path);
            fail.Should().Throw<JsonException>();
            File.ReadAllBytes(path).Should().Equal(before);

            CanonicalJson.WriteFile(SampleCapture.Populated(), path);
            CanonicalJson.ReadText(path).Should().Be(CanonicalJson.Serialize(SampleCapture.Populated()));
        }
        finally
        {
            security.RemoveAccessRule(rule);
            folder.SetAccessControl(security);
        }
    }

    [Fact]
    public void WriteFile_replaces_a_longer_file_completely()
    {
        var path = PathFor("capture.json");
        File.WriteAllText(path, new string('x', 1_000_000));

        CanonicalJson.WriteFile(new DocumentCapture(), path);

        File.ReadAllBytes(path).Should().Equal(Encoding.UTF8.GetBytes(CanonicalJson.Serialize(new DocumentCapture())));
        Directory.GetFileSystemEntries(_root).Should().Equal(path);
    }
}
