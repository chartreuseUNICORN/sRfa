using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using sRfa.Legacy;
using sRfa.Serialization;

namespace sRfa.Model.Tests.Legacy;

/// <summary>Coverage for the famref v1-v4 reader.</summary>
public class FamRefReaderTests
{
    private const string V4Golden = "ME_SingleDuctTerminalUnit_R24.famref.json";
    private const string V1Golden = "ME_SingleDuctTerminalUnit_R24.0001.famref.json";

    private static string PathTo(string fileName) => Path.Combine("TestData", "FamRef", fileName);

    private static string TextOf(string fileName) => File.ReadAllText(PathTo(fileName));

    public static TheoryData<string> AllSidecars =>
    [
        "large-many-types.famref.json",
        V1Golden,
        V4Golden,
        "medium.famref.json",
        "perf.famref.json",
        "relations.famref.json",
        "small.famref.json"
    ];

    // ---- every captured sidecar loads ----

    [Theory]
    [MemberData(nameof(AllSidecars))]
    public void Every_captured_sidecar_loads_and_is_promoted(string fileName)
    {
        var reference = FamRefReader.ReadFile(PathTo(fileName));

        reference.SchemaVersion.Should().Be(SchemaVersions.Current);
        reference.FamilyName.Should().NotBeNullOrEmpty();
        reference.Parameters.Should().NotBeNull();
        reference.Types.Should().NotBeNull();
        reference.Elements.Should().NotBeNull();
        reference.Dimensions.Should().NotBeNull();
        reference.NestedFamilies.Should().NotBeNull();
        reference.SharedParameters.Should().NotBeNull();
        reference.Warnings.Should().NotBeNull();
    }

    // ---- schema v2: promotion must not turn an old format's gap into a claim ----

    [Fact]
    public void Promotion_records_what_the_famref_schema_never_carried()
    {
        var reference = FamRefReader.ReadFile(PathTo(V4Golden));

        reference.SchemaVersion.Should().Be(SchemaVersions.Current);
        reference.NestedFamilies.Should().BeEmpty();
        reference.SharedParameters.Should().BeEmpty();
        reference.Parameters.Should().OnlyContain(p => p.IsReporting == null);

        reference.Warnings.Should().Contain(
            w => w.Contains("never carried NestedFamilies")
                 && w.Contains("unknown here rather than empty"),
            "otherwise a v2 consumer would read those empties as facts about the family");
    }

    [Fact]
    public void Promotion_names_the_fields_the_declared_version_predates()
    {
        var v1 = FamRefReader.ReadFile(PathTo(V1Golden));

        v1.Warnings.Should().Contain(
            w => w.Contains("Promoted from famref v1")
                 && w.Contains("Elements") && w.Contains("Category") && w.Contains("Dimensions"));

        // v4 predates none of them, so only the never-carried warning applies.
        var v4 = FamRefReader.ReadFile(PathTo(V4Golden));
        v4.Warnings.Should().NotContain(w => w.Contains("Promoted from famref v4"),
            "v4 carries elements, category and dimensions, so there is nothing to disclaim");
    }

    [Fact]
    public void The_v4_capture_loads_with_all_of_its_coverage()
    {
        var reference = FamRefReader.ReadFile(PathTo(V4Golden));

        reference.FamilyName.Should().Be("ME_SingleDuctTerminalUnit_R24");
        reference.RevitVersion.Should().Be("2024");
        reference.Category.Should().Be("Mechanical Equipment");
        reference.Parameters.Should().HaveCount(55);
        reference.Types.Should().HaveCount(2);
        reference.Elements.Should().HaveCount(76);
        reference.Dimensions.Should().HaveCount(23);

        reference.CapturedUtc.Should().NotBeNull();
        reference.CapturedUtc!.Value.Kind.Should().Be(DateTimeKind.Utc,
            "the sidecar writes an ISO-8601 instant with a Z suffix");

        // Nothing in the famref format ever populated these three.
        reference.CategoryId.Should().BeNull();
        reference.NestedFamilies.Should().BeEmpty();
        reference.SharedParameters.Should().BeEmpty();
    }

    [Fact]
    public void The_real_v1_capture_loads_with_its_later_sections_absent()
    {
        var reference = FamRefReader.ReadFile(PathTo(V1Golden));

        // The ".0001" is Revit's backup-copy suffix, and it is part of the captured family name —
        // this sidecar was taken from a backup of the same family the v4 golden covers.
        reference.FamilyName.Should().Be("ME_SingleDuctTerminalUnit_R24.0001");
        reference.Parameters.Should().HaveCount(55);
        reference.Types.Should().HaveCount(1);

        reference.Elements.Should().NotBeNull().And.BeEmpty("v1 predates element coverage");
        reference.Dimensions.Should().NotBeNull().And.BeEmpty("v1 predates dimension coverage");
        reference.Category.Should().BeNull(
            "v1 predates the family category — null reads as unknown, never as 'no category'");
    }

    [Fact]
    public void A_v2_sidecar_loads_with_a_null_category()
    {
        var v2 = DownConvert(TextOf(V4Golden), 2, "Category", "Dimensions");

        var reference = FamRefReader.Read(v2);

        reference.Category.Should().BeNull();
        reference.Dimensions.Should().NotBeNull().And.BeEmpty();
        reference.Elements.Should().HaveCount(76, "v2 did have element coverage");
    }

    [Fact]
    public void A_v3_sidecar_loads_with_an_empty_dimensions_list()
    {
        var v3 = DownConvert(TextOf(V4Golden), 3, "Dimensions");

        var reference = FamRefReader.Read(v3);

        reference.Dimensions.Should().NotBeNull().And.BeEmpty();
        reference.Category.Should().Be("Mechanical Equipment", "v3 added the category");
        reference.Elements.Should().HaveCount(76);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Every_readable_version_is_promoted_to_the_current_schema(int declared)
    {
        var json = DownConvert(TextOf(V4Golden), declared);

        FamRefReader.Read(json).SchemaVersion.Should().Be(SchemaVersions.Current);
    }

    // ---- content survives ----

    [Fact]
    public void Connector_values_and_associations_survive()
    {
        var reference = FamRefReader.ReadFile(PathTo(V4Golden));

        var connectors = reference.Elements.Where(e => e.Category == "Connector").ToList();
        connectors.Should().HaveCount(4);

        var connector = connectors.First(c => c.Associations.Count > 0);
        connector.Name.Should().NotBeNullOrEmpty();
        connector.UniqueId.Should().NotBeNullOrEmpty();
        connector.Values.Should().ContainKey("Domain");
        connector.Values.Should().ContainKey("System Classification");
        connector.Associations.Should().NotBeEmpty(
            "an association maps a connector parameter to the family parameter driving it");
    }

    [Fact]
    public void All_four_typed_value_slots_survive()
    {
        var reference = FamRefReader.ReadFile(PathTo(V4Golden));

        // Both value-bearing surfaces, not just type values. In every captured sidecar the
        // ElementId slot appears exclusively on element snapshots — a type's parameter values
        // never carry one — so scanning only Types would leave the fourth slot untested.
        var values = reference.Types.SelectMany(t => t.Values.Values)
            .Concat(reference.Elements.SelectMany(e => e.Values.Values))
            .ToList();

        values.Should().Contain(v => v.AsDouble != null);
        values.Should().Contain(v => v.AsInteger != null);
        values.Should().Contain(v => v.AsString != null);
        values.Should().Contain(v => v.AsElementId != null);
    }

    [Fact]
    public void Dimension_endpoints_keep_their_order_through_a_round_trip()
    {
        var reference = FamRefReader.ReadFile(PathTo(V4Golden));

        var dimension = reference.Dimensions.First(d => d.Endpoints.Count > 1);
        var before = dimension.Endpoints.Select(e => e.ElementUniqueId).ToList();

        var restored = CanonicalJson.Deserialize<FamilyReference>(CanonicalJson.Serialize(reference));
        var after = restored.Dimensions
            .First(d => d.UniqueId == dimension.UniqueId)
            .Endpoints.Select(e => e.ElementUniqueId).ToList();

        after.Should().Equal(before);
    }

    [Theory]
    [MemberData(nameof(AllSidecars))]
    public void A_promoted_sidecar_round_trips_through_canonical_json(string fileName)
    {
        var promoted = FamRefReader.ReadFile(PathTo(fileName));

        var json = CanonicalJson.Serialize(promoted);
        var restored = CanonicalJson.Deserialize<FamilyReference>(json);

        FamilyReferenceComparer.Instance.Equals(promoted, restored).Should().BeTrue();
        CanonicalJson.Serialize(restored).Should().Be(json, "the canonical form must be stable");
    }

    // ---- refusals ----

    [Fact]
    public void A_version_above_the_readable_range_is_refused_by_name()
    {
        var future = DownConvert(TextOf("small.famref.json"), SchemaVersions.LegacyFamRefMax + 1);

        var act = () => FamRefReader.Read(future);

        act.Should().Throw<NotSupportedException>()
            .WithMessage("*v5*")
            .WithMessage("*v1 through v4*");
    }

    [Fact]
    public void A_version_below_the_readable_range_is_refused()
    {
        var act = () => FamRefReader.Read(DownConvert(TextOf("small.famref.json"), 0));

        act.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void A_forge_manifest_is_refused_with_a_pointer_to_the_other_reader()
    {
        var manifest = File.ReadAllText(
            Path.Combine("TestData", "ForgeManifest", "ME_SingleDuctTerminalUnit_R24.json"));

        var act = () => FamRefReader.Read(manifest);

        act.Should().Throw<JsonException>().WithMessage("*ForgeManifestReader*");
    }

    [Fact]
    public void A_document_with_no_schema_version_is_refused()
    {
        var act = () => FamRefReader.Read("""{ "FamilyName": "x" }""");

        act.Should().Throw<JsonException>().WithMessage("*SchemaVersion*");
    }

    [Fact]
    public void A_non_object_document_is_refused()
    {
        var act = () => FamRefReader.Read("[1, 2, 3]");

        act.Should().Throw<JsonException>();
    }

    // A source with NullValueHandling.Include writes an explicit null instead of omitting the
    // key; System.Text.Json then assigns that straight over the field initializer.
    [Fact]
    public void Explicitly_null_collections_are_normalized_to_empty()
    {
        const string json = """
            {
              "SchemaVersion": 4,
              "FamilyName": "nulls",
              "Parameters": null,
              "Types": null,
              "Elements": null,
              "Dimensions": null
            }
            """;

        var reference = FamRefReader.Read(json);

        reference.Parameters.Should().NotBeNull().And.BeEmpty();
        reference.Types.Should().NotBeNull().And.BeEmpty();
        reference.Elements.Should().NotBeNull().And.BeEmpty();
        reference.Dimensions.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void Null_input_is_refused()
    {
        var act = () => FamRefReader.Read(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void A_missing_file_is_refused()
    {
        var act = () => FamRefReader.ReadFile(PathTo("does-not-exist.famref.json"));

        act.Should().Throw<FileNotFoundException>();
    }

    /// <summary>Derives an older sidecar from the real v4 capture by dropping sections that version lacked.</summary>
    private static string DownConvert(string json, int schemaVersion, params string[] removeKeys)
    {
        var root = JsonNode.Parse(json)!.AsObject();

        foreach (var key in removeKeys)
        {
            root.Remove(key).Should().BeTrue(
                $"the v4 golden should contain {key} — if it does not, this down-conversion is a no-op "
                + "and the test below it proves nothing");
        }

        root["SchemaVersion"] = schemaVersion;
        return root.ToJsonString();
    }
}
