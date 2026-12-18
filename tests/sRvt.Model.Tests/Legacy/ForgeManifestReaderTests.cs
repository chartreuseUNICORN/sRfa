using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using sRvt.Legacy;
using sRvt.Legacy.ForgeManifest;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Legacy;

/// <summary>
/// Coverage for the FamilyForge <c>family.json</c> 0.1.0 reader — the one legacy format that
/// needs a real mapping layer rather than a version promotion.
/// </summary>
public class ForgeManifestReaderTests
{
    private const string Anchor = "ME_SingleDuctTerminalUnit_R24.json";

    private static string PathTo(string fileName) => Path.Combine("TestData", "ForgeManifest", fileName);

    /// <summary>
    /// Schema v2 makes an empty collection a positive claim, so promotion must disclaim the ones
    /// 0.1.0 could never fill. The manifest recorded connectors but no reference planes, materials
    /// or geometry, and no dimensions at all.
    /// </summary>
    [Fact]
    public void Promotion_records_what_the_manifest_format_never_carried()
    {
        var reference = ForgeManifestReader.ReadFile(PathTo(Anchor));

        reference.SchemaVersion.Should().Be(SchemaVersions.Current);
        reference.Dimensions.Should().BeEmpty();
        reference.Elements.Should().OnlyContain(e => e.Category == "Connector");

        reference.Warnings.Should().Contain(
            w => w.Contains("recorded connectors only") && w.Contains("unknown here rather than absent"));
        reference.Warnings.Should().Contain(
            w => w.Contains("never carried dimensions") && w.Contains("unknown here rather than empty"));
    }

    public static TheoryData<string> AllManifests =>
    [
        "AT_SupplyDiffuser.json",
        "GA_RefLoc_R22.json",
        "GA_RotFam-Stage2_R24.json",
        "GA_Target_R22.json",
        "GA_Triangle_R23.json",
        "MC_Sensor_R24.json",
        "ME_BuiltUpAHU_R20.json",
        Anchor
    ];

    [Theory]
    [MemberData(nameof(AllManifests))]
    public void Every_captured_manifest_promotes(string fileName)
    {
        var reference = ForgeManifestReader.ReadFile(PathTo(fileName));

        reference.SchemaVersion.Should().Be(SchemaVersions.Current);
        reference.FamilyName.Should().NotBeNullOrEmpty();
        reference.SourcePath.Should().NotBeNullOrEmpty();
        reference.CategoryId.Should().NotBeNull();

        // 0.1.0 captured neither, and null says so rather than inventing a value.
        reference.RevitVersion.Should().BeNull();
        reference.CapturedUtc.Should().BeNull();

        // 0.1.0 had no coverage for either. Four of the eight manifests capture no connectors at
        // all, so this has to be phrased as "nothing but connectors" rather than "only
        // connectors" — the latter fails on an empty collection.
        reference.Dimensions.Should().BeEmpty();
        reference.Elements.Should().NotContain(e => e.Category != "Connector",
            "connectors are the only element kind 0.1.0 recorded");
    }

    [Fact]
    public void The_anchor_manifest_maps_field_for_field()
    {
        var reference = ForgeManifestReader.ReadFile(PathTo(Anchor));

        reference.FamilyName.Should().Be("ME_SingleDuctTerminalUnit_R24");
        reference.Category.Should().Be("OST_MechanicalEquipment");
        reference.CategoryId.Should().Be(-2001140);
        reference.SourcePath.Should().EndWith(".rfa", "filePath maps onto SourcePath");

        reference.Parameters.Should().HaveCount(55);
        reference.Types.Should().HaveCount(1);
        reference.NestedFamilies.Should().HaveCount(7);
        reference.SharedParameters.Should().HaveCount(34);
        reference.Elements.Should().HaveCount(4, "the four connectors");

        var shared = reference.Parameters.First(p => p.IsShared);
        shared.DataTypeId.Should().StartWith("autodesk.spec", "dataType maps onto DataTypeId");
        shared.GroupTypeId.Should().StartWith("autodesk.parameter.group",
            "parameterGroup maps onto GroupTypeId");
        shared.SharedGuid.Should().NotBeNullOrEmpty("sharedParameterGuid maps onto SharedGuid");
        shared.IsReporting.Should().NotBeNull("0.1.0 captured this and famref never did");
        shared.BuiltInId.Should().BeNull("0.1.0 never captured built-in parameter identity");
    }

    /// <summary>
    /// Connectors carry no identity in 0.1.0, so the promoted name is synthesized and the unique
    /// id stays null. This test exists to keep that visible: it is the reason a promoted manifest
    /// cannot be matched connector-for-connector against a famref capture.
    /// </summary>
    [Fact]
    public void Connectors_get_a_synthetic_name_and_no_unique_id()
    {
        var reference = ForgeManifestReader.ReadFile(PathTo(Anchor));

        var connectors = reference.Elements.Where(e => e.Category == "Connector").ToList();
        connectors.Should().HaveCount(4);

        connectors.Select(c => c.Name).Should().OnlyHaveUniqueItems(
            "the 1-based index is what keeps otherwise identical connectors distinguishable");
        connectors[0].Name.Should().Be("DomainElectrical 1");
        connectors.Should().OnlyContain(c => c.UniqueId == null,
            "0.1.0 recorded no connector identity, and a synthetic id would be worse than none");
    }

    /// <summary>
    /// 0.1.0's connector <c>direction</c> is a geometric vector; FamilyDiff's "Flow Direction" is
    /// an in/out enum. Mapping the first onto the second by name would produce a diff that
    /// compares a vector against an enum and reports every connector as changed.
    /// </summary>
    [Fact]
    public void Connector_direction_is_not_mapped_onto_flow_direction()
    {
        var connector = ForgeManifestReader.ReadFile(PathTo(Anchor))
            .Elements.First(e => e.Category == "Connector");

        connector.Values.Should().ContainKey("Direction");
        connector.Values.Should().NotContainKey("Flow Direction");
        connector.Values["Direction"].AsString.Should().StartWith("(",
            "it is a vector literal, which is exactly why it must not claim to be a flow enum");

        // These three do mean the same thing in both tools, so they use FamilyDiff's key names.
        connector.Values.Should().ContainKeys("Domain", "System Classification", "Shape");
    }

    /// <summary>
    /// <c>MC_Sensor_R24</c> is the only one of the eight captured manifests that records an
    /// <c>elementIdValue</c> — five of them. The anchor family has none, so this cannot ride along
    /// with the other anchor tests.
    /// </summary>
    [Fact]
    public void Element_id_values_become_invariant_strings()
    {
        var values = ForgeManifestReader.ReadFile(PathTo("MC_Sensor_R24.json"))
            .Types.SelectMany(t => t.Values.Values)
            .Where(v => v.AsElementId != null)
            .ToList();

        values.Should().HaveCount(5, "that is what the manifest carries");
        values.Should().OnlyContain(v => !v.AsElementId!.Contains(","),
            "invariant formatting — a digit-grouping locale would write \"1,351,264\"");
    }

    /// <summary>
    /// The evidence behind dropping <c>parameterValues[].storageType</c> during promotion. It
    /// duplicates the parameter definition's storage type, and this re-checks that across the
    /// whole captured corpus on every run — so if a manifest ever breaks the assumption, the drop
    /// stops being silent.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllManifests))]
    public void Per_value_storage_type_is_redundant_in_every_golden(string fileName)
    {
        var metadata = CanonicalJson.Deserialize<FamilyMetadata>(File.ReadAllText(PathTo(fileName)));

        var declared = metadata.Parameters.ToDictionary(p => p.Name, p => p.StorageType);

        foreach (var type in metadata.Types)
        {
            foreach (var entry in type.ParameterValues)
            {
                declared.Should().ContainKey(entry.Key,
                    $"{fileName}: a value with no parameter definition would lose its storage type "
                    + "when the duplicated field is dropped");
                entry.Value.StorageType.Should().Be(declared[entry.Key],
                    $"{fileName}: parameter '{entry.Key}' disagrees with its own definition");
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllManifests))]
    public void A_promoted_manifest_round_trips_through_canonical_json(string fileName)
    {
        var promoted = ForgeManifestReader.ReadFile(PathTo(fileName));

        var json = CanonicalJson.Serialize(promoted);
        var restored = CanonicalJson.Deserialize<FamilyReference>(json);

        FamilyReferenceComparer.Instance.Equals(promoted, restored).Should().BeTrue();
        CanonicalJson.Serialize(restored).Should().Be(json);
    }

    // ---- refusals ----

    [Fact]
    public void A_famref_sidecar_is_refused_with_a_pointer_to_the_other_reader()
    {
        var famref = File.ReadAllText(
            Path.Combine("TestData", "FamRef", "small.famref.json"));

        var act = () => ForgeManifestReader.Read(famref);

        act.Should().Throw<JsonException>().WithMessage("*FamRefReader*");
    }

    [Fact]
    public void An_unknown_manifest_version_is_refused_by_name()
    {
        const string json = """{ "schemaVersion": "0.2.0", "familyName": "x" }""";

        var act = () => ForgeManifestReader.Read(json);

        act.Should().Throw<NotSupportedException>()
            .WithMessage("*0.2.0*")
            .WithMessage("*0.1.0*");
    }

    [Fact]
    public void A_document_with_no_schema_version_is_refused()
    {
        var act = () => ForgeManifestReader.Read("""{ "familyName": "x" }""");

        act.Should().Throw<JsonException>().WithMessage("*schemaVersion*");
    }

    [Fact]
    public void Null_input_is_refused()
    {
        var read = () => ForgeManifestReader.Read(null!);
        var promote = () => ForgeManifestReader.Promote(null!);

        read.Should().Throw<ArgumentNullException>();
        promote.Should().Throw<ArgumentNullException>();
    }

    // ---- the cross-format anchor ----

    /// <summary>
    /// <c>ME_SingleDuctTerminalUnit_R24</c> is the one family both tools captured, which makes it
    /// the only place the merged schema can be checked against reality rather than against a
    /// design document.
    /// </summary>
    [Fact]
    public void Both_tools_captured_exactly_the_same_55_parameters()
    {
        var fromFamRef = FamRefReader.ReadFile(
            Path.Combine("TestData", "FamRef", "ME_SingleDuctTerminalUnit_R24.famref.json"));
        var fromManifest = ForgeManifestReader.ReadFile(PathTo(Anchor));

        var famRefNames = fromFamRef.Parameters.Select(p => p.Name).ToList();
        var manifestNames = fromManifest.Parameters.Select(p => p.Name).ToList();

        famRefNames.Should().HaveCount(55);
        manifestNames.Should().BeEquivalentTo(famRefNames,
            "two independently written extractors reading the same .rfa agree on the parameter "
            + "set — which is the evidence that one merged schema can serve both");

        fromFamRef.Parameters.Count(p => p.IsShared)
            .Should().Be(fromManifest.SharedParameters.Count,
                "famref marks shared parameters with a flag, the manifest lists them separately; "
                + "the two encodings must agree on how many there are");
    }

    /// <summary>
    /// The two tools encode the family's category differently, which is exactly why schema v1
    /// carries <c>CategoryId</c> alongside <c>Category</c>: the integer id is the one form that
    /// does not vary between them or with the host's UI language.
    /// </summary>
    [Fact]
    public void The_two_tools_disagree_on_category_encoding()
    {
        var fromFamRef = FamRefReader.ReadFile(
            Path.Combine("TestData", "FamRef", "ME_SingleDuctTerminalUnit_R24.famref.json"));
        var fromManifest = ForgeManifestReader.ReadFile(PathTo(Anchor));

        fromFamRef.Category.Should().Be("Mechanical Equipment", "FamilyDiff writes the display name");
        fromManifest.Category.Should().Be("OST_MechanicalEquipment", "FamilyForge writes the enum name");
        fromFamRef.Category.Should().NotBe(fromManifest.Category);

        fromManifest.CategoryId.Should().Be(-2001140);
        fromFamRef.CategoryId.Should().BeNull("famref never carried the id — the gap v1 closes");
    }

    /// <summary>
    /// The nested-family lists are not two encodings of one thing: FamilyDiff records the
    /// instances <i>placed</i> in the document, FamilyForge the families <i>loaded</i> into it. A
    /// family can be loaded without being placed, and one placed family yields many instances. That
    /// is why schema v1 keeps both rather than collapsing them.
    /// </summary>
    [Fact]
    public void The_two_nested_family_representations_measure_different_things()
    {
        var fromFamRef = FamRefReader.ReadFile(
            Path.Combine("TestData", "FamRef", "ME_SingleDuctTerminalUnit_R24.famref.json"));
        var fromManifest = ForgeManifestReader.ReadFile(PathTo(Anchor));

        var placedInstances = fromFamRef.Elements
            .Where(e => e.Category == "Nested Family")
            .ToList();
        placedInstances.Should().HaveCount(13, "these are instances, and they repeat");

        var loadedFamilies = fromManifest.NestedFamilies;
        loadedFamilies.Should().HaveCount(7, "these are distinct loaded family definitions");

        // "Family : Type" is FamilyDiff's instance naming; the part before the separator is the
        // family, and every family it saw placed must be one the manifest saw loaded.
        var placedFamilyNames = placedInstances
            .Select(e => e.Name!.Split([" : "], StringSplitOptions.None)[0])
            .Distinct()
            .ToList();

        placedFamilyNames.Should().HaveCount(3);
        placedFamilyNames.Should().BeSubsetOf(loadedFamilies.Select(n => n.Name),
            "placed implies loaded — the reverse does not hold, which is the whole point");
    }
}
