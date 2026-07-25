using System;
using System.IO;
using System.Linq;
using System.Text;
using RevitFamily.Serialization;

namespace RevitFamily.Model.Tests.Serialization;

/// <summary>
/// The file-level half of the canonical contract. Encoding is not an implementation detail here:
/// a byte-order mark is three bytes that make an otherwise identical capture compare unequal, and
/// .NET's default <c>UTF8Encoding</c> emits one. Ported in spirit from FamilyDiff's
/// <c>Serialize_FileContents_AreByteIdenticalTo_SerializeToString</c>.
/// </summary>
public class CanonicalJsonFileTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "RevitFamilyTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort — a leaked temp directory is not worth failing a test run over.
        }

        GC.SuppressFinalize(this);
    }

    private string PathFor(string name) => Path.Combine(_root, name);

    [Fact]
    public void WriteFile_emits_no_byte_order_mark()
    {
        var path = PathFor("family.json");

        CanonicalJson.WriteFile(SampleFamily.Populated(), path);

        var bytes = File.ReadAllBytes(path);
        bytes.Should().NotBeEmpty();
        bytes.Take(3).Should().NotEqual([(byte)0xEF, (byte)0xBB, (byte)0xBF],
            "a BOM is three bytes of difference between two otherwise identical captures");
        bytes[0].Should().Be((byte)'{');
    }

    [Fact]
    public void WriteFile_content_is_byte_identical_to_Serialize()
    {
        var model = SampleFamily.Populated();
        var expected = CanonicalJson.Serialize(model);
        var path = PathFor("family.json");

        CanonicalJson.WriteFile(model, path);

        File.ReadAllText(path).Should().Be(expected);
        File.ReadAllBytes(path).Should().Equal(Encoding.UTF8.GetBytes(expected));
    }

    [Fact]
    public void WriteFile_ends_the_file_with_a_single_lf_and_no_cr()
    {
        var path = PathFor("family.json");

        CanonicalJson.WriteFile(SampleFamily.Populated(), path);

        var bytes = File.ReadAllBytes(path);
        bytes[bytes.Length - 1].Should().Be((byte)'\n');
        bytes.Should().NotContain((byte)'\r',
            "the writer normalizes CRLF to LF, and File.WriteAllText must not undo that on Windows");
    }

    [Fact]
    public void WriteFile_creates_the_directory()
    {
        var path = PathFor(Path.Combine("nested", "deeper", "family.json"));

        CanonicalJson.WriteFile(SampleFamily.Populated(), path);

        File.Exists(path).Should().BeTrue();
    }

    /// <summary>
    /// Readers permissive, writers strict: this library never writes a BOM, but something else
    /// might have, and refusing to read such a file would be a needless failure.
    /// </summary>
    [Fact]
    public void ReadText_tolerates_a_byte_order_mark_it_would_never_write()
    {
        var path = PathFor("with-bom.json");
        Directory.CreateDirectory(_root);
        var json = CanonicalJson.Serialize(SampleFamily.Populated());
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        File.ReadAllBytes(path)[0].Should().Be(0xEF, "the fixture really does start with a BOM");

        CanonicalJson.ReadText(path).Should().Be(json);
    }

    [Fact]
    public void ReadFile_round_trips_what_WriteFile_wrote()
    {
        var model = SampleFamily.Populated();
        var path = PathFor("family.json");

        CanonicalJson.WriteFile(model, path);
        var restored = CanonicalJson.ReadFile<FamilyReference>(path);

        FamilyReferenceComparer.Instance.Equals(model, restored).Should().BeTrue();
    }

    [Fact]
    public void ReadText_refuses_a_missing_file()
    {
        var act = () => CanonicalJson.ReadText(PathFor("absent.json"));

        act.Should().Throw<FileNotFoundException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_path_is_refused(string? path)
    {
        var write = () => CanonicalJson.WriteFile(SampleFamily.Populated(), path!);
        var read = () => CanonicalJson.ReadText(path!);

        write.Should().Throw<ArgumentException>();
        read.Should().Throw<ArgumentException>();
    }
}
