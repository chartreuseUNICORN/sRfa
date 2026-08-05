using System;
using System.Globalization;
using sRfa.Serialization;

namespace sRfa.Model.Tests;

/// <summary>Round-trip tests for FamilyReference through CanonicalJson.</summary>
public class FamilyModelRoundTripTests
{
    private static readonly FamilyReferenceComparer Comparer = FamilyReferenceComparer.Instance;

    public static TheoryData<string> MutationCases
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var key in SampleFamily.Mutations.Keys)
            {
                data.Add(key);
            }

            return data;
        }
    }

    [Fact]
    public void Round_trip_preserves_a_fully_populated_model()
    {
        var original = SampleFamily.Populated();

        var restored = CanonicalJson.Deserialize<FamilyReference>(CanonicalJson.Serialize(original));

        Comparer.Equals(original, restored).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(MutationCases))]
    public void Changing_any_single_member_changes_the_json(string member)
    {
        var original = CanonicalJson.Serialize(SampleFamily.Populated());

        var mutated = SampleFamily.Populated();
        SampleFamily.Mutations[member](mutated);

        CanonicalJson.Serialize(mutated).Should().NotBe(original,
            $"{member} must be serialized, or the round-trip test cannot be covering it");
    }

    [Fact]
    public void Serializing_an_unchanged_model_twice_is_byte_identical()
    {
        var model = SampleFamily.Populated();

        CanonicalJson.Serialize(model).Should().Be(CanonicalJson.Serialize(model));
    }

    [Fact]
    public void Serializing_a_restored_model_reproduces_the_same_bytes()
    {
        var first = CanonicalJson.Serialize(SampleFamily.Populated());

        var second = CanonicalJson.Serialize(CanonicalJson.Deserialize<FamilyReference>(first));

        second.Should().Be(first);
    }

    [Fact]
    public void Captured_utc_survives_the_round_trip_including_its_kind()
    {
        var restored = CanonicalJson.Deserialize<FamilyReference>(
            CanonicalJson.Serialize(SampleFamily.Populated()));

        restored.CapturedUtc.Should().NotBeNull();
        restored.CapturedUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);
        restored.CapturedUtc.Value.Ticks.Should().Be(SampleFamily.CapturedUtc.Ticks,
            "sub-second precision must not be truncated");
    }

    [Fact]
    public void Captured_utc_is_written_with_a_z_suffix()
    {
        var json = CanonicalJson.Serialize(SampleFamily.Populated());

        json.Should().Contain("\"capturedUtc\": \"2026-07-23T12:57:58.2860283Z\"");
    }

    [Fact]
    public void Dictionary_keys_are_left_alone_while_property_names_are_camel_cased()
    {
        var json = CanonicalJson.Serialize(SampleFamily.Populated());

        json.Should().Contain("\"familyName\":", "property names are camelCase");
        json.Should().Contain("\"Visibility/Graphics Overrides\":",
            "a parameter name is data, not a property name");
        json.Should().NotContain("\"visibility/Graphics Overrides\":");
        json.Should().Contain("\"Duct Width\":", "association keys are data too");
    }

    [Fact]
    public void Doubles_are_written_as_invariant_g17()
    {
        var expected = SampleFamily.DiscriminatingDouble.ToString("G17", CultureInfo.InvariantCulture);
        expected.Should().Be("0.10000000000000001",
            "the sample double must format differently under G17 and shortest-round-trip, or "
            + "this proves nothing");

        var json = CanonicalJson.Serialize(SampleFamily.Populated());

        json.Should().Contain("\"asDouble\": " + expected);
        json.Should().Contain("\"value\": " + expected, "DimensionSnapshot.Value is a double? too");
    }

    [Fact]
    public void Unset_members_are_omitted_and_come_back_as_null()
    {
        var bare = new FamilyReference();

        var json = CanonicalJson.Serialize(bare);

        json.Should().NotContain("\"familyName\"");
        json.Should().NotContain("\"category\"");
        json.Should().NotContain("\"categoryId\"");
        json.Should().NotContain("\"capturedUtc\"",
            "an unset capture time is absent, not 0001-01-01 — that is why it is nullable");
        json.Should().NotContain("null");

        // Empty collections are written, not omitted: WhenWritingNull drops nulls only. That is
        // also what both legacy formats do.
        json.Should().Contain("\"parameters\": []");

        var restored = CanonicalJson.Deserialize<FamilyReference>(json);
        restored.FamilyName.Should().BeNull();
        restored.CategoryId.Should().BeNull();
        Comparer.Equals(bare, restored).Should().BeTrue();
    }

    [Fact]
    public void A_new_model_is_stamped_with_the_current_schema_version()
    {
        new FamilyReference().SchemaVersion.Should().Be(SchemaVersions.Current);
        SchemaVersions.Current.Should().Be(2);
    }

    [Fact]
    public void The_model_assembly_references_nothing_from_autodesk()
    {
        var referenced = typeof(FamilyReference).Assembly.GetReferencedAssemblies();

        referenced.Should().NotContain(
            name => name.Name != null && name.Name.StartsWith("Autodesk", StringComparison.OrdinalIgnoreCase),
            "sRfa.Model must stay Revit-free");
    }
}
