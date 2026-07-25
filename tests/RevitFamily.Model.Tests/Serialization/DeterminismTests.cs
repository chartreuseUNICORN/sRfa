using System.IO;
using RevitFamily.Legacy.ForgeManifest;
using RevitFamily.Serialization;

namespace RevitFamily.Model.Tests.Serialization;

/// <summary>
/// The determinism gate. Ported from
/// <c>FamilyForge.Core.Tests\Manifest\DeterminismTests.cs</c>; the only changes are the
/// TestData subdirectory and the generic type argument. Everything else — the same eight real
/// captured manifests, the same four assertions — is deliberately unchanged, so this stays a
/// regression test against the behaviour FamilyForge proved rather than a rewrite of it.
///
/// If these fail, the canonical format is broken and nothing downstream of it can be trusted.
/// </summary>
public class DeterminismTests
{
    private static string GetTestDataPath(string fileName) =>
        Path.Combine("TestData", "ForgeManifest", fileName);

    public static TheoryData<string> GoldenFiles =>
    [
        "AT_SupplyDiffuser.json",
        "GA_RefLoc_R22.json",
        "GA_RotFam-Stage2_R24.json",
        "GA_Target_R22.json",
        "GA_Triangle_R23.json",
        "MC_Sensor_R24.json",
        "ME_BuiltUpAHU_R20.json",
        "ME_SingleDuctTerminalUnit_R24.json"
    ];

    [Theory]
    [MemberData(nameof(GoldenFiles))]
    public void Golden_file_round_trips_to_identical_json(string fileName)
    {
        var originalJson = File.ReadAllText(GetTestDataPath(fileName));
        var metadata = CanonicalJson.Deserialize<FamilyMetadata>(originalJson);
        var reserialized = CanonicalJson.Serialize(metadata);

        reserialized.Should().Be(originalJson,
            $"round-trip of {fileName} should produce byte-identical output");
    }

    [Theory]
    [MemberData(nameof(GoldenFiles))]
    public void Golden_file_deserializes_without_error(string fileName)
    {
        var json = File.ReadAllText(GetTestDataPath(fileName));
        var metadata = CanonicalJson.Deserialize<FamilyMetadata>(json);

        metadata.Should().NotBeNull();
        metadata.FamilyName.Should().NotBeNullOrEmpty();
        metadata.SchemaVersion.Should().Be(SchemaVersions.LegacyForgeManifest);
    }

    [Theory]
    [MemberData(nameof(GoldenFiles))]
    public void Golden_file_has_lf_line_endings(string fileName)
    {
        var json = File.ReadAllText(GetTestDataPath(fileName));

        json.Should().NotContain("\r\n",
            $"{fileName} should use LF-only line endings");
    }

    [Theory]
    [MemberData(nameof(GoldenFiles))]
    public void Golden_file_ends_with_newline(string fileName)
    {
        var json = File.ReadAllText(GetTestDataPath(fileName));

        json.Should().EndWith("\n",
            $"{fileName} should end with a trailing newline");
    }

    /// <summary>
    /// Guards the fixtures themselves, not the serializer. The three tests above read through
    /// <c>File.ReadAllText</c>, which is line-ending agnostic — so if git ever normalised these
    /// goldens on checkout, the LF assertions would still pass against rewritten bytes and the
    /// determinism gate would quietly be testing nothing. This reads raw bytes instead, and
    /// fails if the `-text` attribute in .gitattributes stops doing its job.
    /// </summary>
    [Theory]
    [MemberData(nameof(GoldenFiles))]
    public void Golden_file_bytes_are_unmodified_on_disk(string fileName)
    {
        var bytes = File.ReadAllBytes(GetTestDataPath(fileName));

        bytes.Should().NotBeEmpty();
        bytes[0].Should().NotBe(0xEF, "the goldens have no UTF-8 BOM");
        bytes[bytes.Length - 1].Should().Be((byte)'\n', "the goldens end with a single LF");

        for (var i = 1; i < bytes.Length; i++)
        {
            if (bytes[i] == (byte)'\n')
            {
                bytes[i - 1].Should().NotBe((byte)'\r',
                    $"{fileName} must be LF-only on disk — a CR at offset {i - 1} means git " +
                    "rewrote the file and the determinism gate is no longer testing real bytes");
            }
        }
    }
}
