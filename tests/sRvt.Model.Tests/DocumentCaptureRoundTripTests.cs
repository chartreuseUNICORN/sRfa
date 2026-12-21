using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary>
/// The capture envelope survives the canonical serializer intact and deterministically — the
/// step 2 half of docs/PROJECT-CAPTURE-PLAN.md's determinism gate.
/// </summary>
public class DocumentCaptureRoundTripTests
{
    private static readonly DocumentCaptureComparer Comparer = DocumentCaptureComparer.Instance;

    public static TheoryData<string> MutationCases
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var key in SampleCapture.Mutations.Keys)
            {
                data.Add(key);
            }

            return data;
        }
    }

    [Fact]
    public void Round_trip_preserves_a_fully_populated_capture()
    {
        var original = SampleCapture.Populated();

        var restored = CanonicalJson.Deserialize<DocumentCapture>(CanonicalJson.Serialize(original));

        Comparer.Equals(original, restored).Should().BeTrue();
    }

    /// <summary>Closes the round-trip test's blind spot: a member never written would also round-trip.</summary>
    [Theory]
    [MemberData(nameof(MutationCases))]
    public void Changing_any_single_member_changes_the_json(string member)
    {
        var original = CanonicalJson.Serialize(SampleCapture.Populated());

        var mutated = SampleCapture.Populated();
        SampleCapture.Mutations[member](mutated);

        CanonicalJson.Serialize(mutated).Should().NotBe(original,
            $"{member} must be serialized, or the round-trip test cannot be covering it");
    }

    /// <summary>A capture written before nodes had geometry keeps its bytes.</summary>
    [Fact]
    public void A_node_without_geometry_does_not_mention_it()
    {
        CanonicalJson.Serialize(new Node()).Should().Be("{\n  \"members\": {},\n  \"parameters\": []\n}\n");
    }

    [Fact]
    public void Serializing_an_unchanged_capture_twice_is_byte_identical()
    {
        CanonicalJson.Serialize(SampleCapture.Populated())
            .Should().Be(CanonicalJson.Serialize(SampleCapture.Populated()));
    }

    [Fact]
    public void Serializing_a_restored_capture_reproduces_the_same_bytes()
    {
        var first = CanonicalJson.Serialize(SampleCapture.Populated());

        var second = CanonicalJson.Serialize(CanonicalJson.Deserialize<DocumentCapture>(first));

        second.Should().Be(first);
    }

    /// <summary>
    /// The adapter fills Nodes and Geometry in whatever order its collectors return elements; the
    /// bytes must not depend on it.
    /// </summary>
    [Fact]
    public void Map_insertion_order_does_not_reach_the_bytes()
    {
        var forward = SampleCapture.Populated();
        forward.Geometry["0000000000000000000000000000000000000000000000000000000000000000"] = new GeometryBlob();

        var reversed = SampleCapture.Populated();
        reversed.Geometry["0000000000000000000000000000000000000000000000000000000000000000"] = new GeometryBlob();
        reversed.Nodes = reversed.Nodes.Reverse().ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        reversed.Geometry = reversed.Geometry.Reverse().ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        var wall = reversed.Nodes[SampleCapture.WallId];
        wall.Members = wall.Members.Reverse().ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

        reversed.Nodes.Keys.Should().NotEqual(forward.Nodes.Keys);
        reversed.Geometry.Keys.Should().NotEqual(forward.Geometry.Keys);
        CanonicalJson.Serialize(reversed).Should().Be(CanonicalJson.Serialize(forward));
    }

    [Fact]
    public void The_envelope_writes_kind_and_schema_version_at_the_top_level()
    {
        using var document = JsonDocument.Parse(CanonicalJson.Serialize(new DocumentCapture()));

        document.RootElement.GetProperty("kind").GetString().Should().Be("project");
        document.RootElement.GetProperty("schemaVersion").GetInt32().Should().Be(2);
    }

    [Fact]
    public void Document_capture_schema_is_registered_beside_the_family_schema()
    {
        SchemaVersions.DocumentCaptureCurrent.Should().Be(2);
        SchemaVersions.Current.Should().Be(2, "the family schema is versioned independently");
    }

    /// <summary>
    /// Cross-runtime determinism: G17 of -0.0 is "0" on net48 and "-0" on net8. The writer folds
    /// it, so this net8 test run produces what a net48 run does. Covers both converters (a
    /// non-nullable summary double and a nullable family parameter double).
    /// </summary>
    [Fact]
    public void Negative_zero_is_written_as_zero_on_every_runtime()
    {
        var capture = new DocumentCapture
        {
            Geometry = { ["h"] = new GeometryBlob { Summary = new GeometrySummary { Volume = -0.0 } } }
        };
        CanonicalJson.Serialize(capture).Should().Contain("\"volume\": 0\n").And.NotContain("-0");

        var family = SampleFamily.Populated();
        family.Types[0].Values["Width"].AsDouble = -0.0;
        var json = CanonicalJson.Serialize(family);
        json.Should().NotMatchRegex(@": -0\s*[,\n]");
        using var document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("types")[0].GetProperty("values").GetProperty("Width").GetProperty("asDouble")
            .GetRawText().Should().Be("0", "the value is written, not left out");
    }

    [Fact]
    public void File_write_then_read_is_byte_identical_and_equal()
    {
        var path = Path.Combine(Path.GetTempPath(), "srvt-capture-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var original = SampleCapture.Populated();
            DocumentCaptureFile.Write(original, path);

            var bytes = File.ReadAllBytes(path);
            bytes.Take(3).Should().NotEqual(new byte[] { 0xEF, 0xBB, 0xBF }, "no BOM");
            var text = Encoding.UTF8.GetString(bytes);
            text.Should().StartWith("{\n\"capturedUtc\":").And.Contain("\n\"declarations\":{\n\"parameters\":{\n")
                .And.Contain("\n\"schemaVersion\":2,\n").And.EndWith("\n}\n").And.NotContain("\r");

            var read = DocumentCaptureFile.Read(path);
            Comparer.Equals(original, read).Should().BeTrue();
            CanonicalJson.Serialize(read).Should().Be(CanonicalJson.Serialize(original));

            // Save, load and save again: the same bytes.
            DocumentCaptureFile.Write(read, path);
            File.ReadAllBytes(path).Should().Equal(bytes);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---- kind detection ----

    [Fact]
    public void A_capture_is_detected_by_its_kind()
    {
        DocumentCaptureFile.DetectKind(CanonicalJson.Serialize(SampleCapture.Populated()))
            .Should().Be(DocumentKinds.Project);
    }

    public static TheoryData<string> FamilyFixtures
    {
        get
        {
            var data = new TheoryData<string>();
            var root = Path.Combine(AppContext.BaseDirectory, "TestData");
            foreach (var dir in new[] { "FamRef", "ForgeManifest", "Capture" })
            {
                foreach (var file in Directory.GetFiles(Path.Combine(root, dir), "*.json").OrderBy(f => f, StringComparer.Ordinal))
                    data.Add(Path.Combine(dir, Path.GetFileName(file)));
            }

            return data;
        }
    }

    /// <summary>Back-compat: no family document written so far has a top-level kind.</summary>
    [Theory]
    [MemberData(nameof(FamilyFixtures))]
    public void Every_family_fixture_detects_as_no_kind(string relative)
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", relative));

        DocumentCaptureFile.DetectKind(json).Should().BeNull();
    }

    [Fact]
    public void A_non_object_document_has_no_kind_and_is_left_to_the_family_readers()
    {
        DocumentCaptureFile.DetectKind("[1, 2]").Should().BeNull();
    }

    [Fact]
    public void A_non_string_kind_is_rejected()
    {
        var act = () => DocumentCaptureFile.DetectKind("{\"kind\": 1}");

        act.Should().Throw<JsonException>().WithMessage("*kind*string*");
    }

    [Fact]
    public void Kind_matches_case_insensitively_like_the_deserializer()
    {
        DocumentCaptureFile.DetectKind("{\"Kind\": \"project\"}").Should().Be("project");
    }
}
