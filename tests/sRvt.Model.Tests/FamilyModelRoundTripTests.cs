using System;
using System.Globalization;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary>
/// The schema v1 half of the contract: the model survives the canonical serializer intact, and
/// serializing an unchanged model twice produces the same bytes. Determinism itself is proved
/// against the real captured goldens in
/// <see cref="Serialization.DeterminismTests"/>; this proves the v1 shape does not break it.
/// </summary>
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

    /// <summary>
    /// The round-trip assertion above only covers what actually reaches the JSON. This closes
    /// that gap from the other side: if a member were <c>[JsonIgnore]</c>d, or shadowed, or
    /// otherwise never written, changing it would leave the output identical and this fails —
    /// while the round trip would still pass, because the member never left memory.
    /// </summary>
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

    /// <summary>
    /// A round trip that silently converted the timestamp to local time would still compare equal
    /// as an instant but would serialize with a numeric offset instead of "Z" — a different byte
    /// sequence on every machine outside UTC.
    /// </summary>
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

    /// <summary>
    /// Property names are camel-cased; dictionary keys are data and must not be. Parameter names
    /// like "Visibility/Graphics Overrides" and "Default Elevation" come straight from the Revit
    /// document, and rewriting them would break every consumer that looks a parameter up by name.
    /// </summary>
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

    /// <summary>
    /// Absence has meaning in this model — <c>null</c> category reads as "not recorded", not "no
    /// category" — so nulls are omitted rather than written, and a reader restores them as null.
    /// </summary>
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

    /// <summary>A file from before combinations were read keeps its bytes.</summary>
    [Fact]
    public void Members_that_were_not_recorded_are_not_written_and_differ_from_an_empty_list()
    {
        var old = SampleFamily.Populated();
        old.Elements[1].Members = null;
        var json = CanonicalJson.Serialize(old);
        json.Should().NotContain("\"members\": [");

        var restored = CanonicalJson.Deserialize<FamilyReference>(json);
        Comparer.Equals(old, restored).Should().BeTrue();
        CanonicalJson.Serialize(restored).Should().Be(json);

        restored.Elements[1].Members = [];
        Comparer.Equals(old, restored).Should().BeFalse();
    }

    /// <summary>
    /// Files from before geometry was read have neither member. They must keep their bytes, and must not
    /// turn into a claim that the family has no geometry, which is what an empty table says.
    /// </summary>
    [Fact]
    public void A_capture_without_geometry_stays_one_and_differs_from_one_that_found_none()
    {
        var old = SampleFamily.Populated();
        old.Geometry = null;
        old.Elements[0].Geometry = null;
        var json = CanonicalJson.Serialize(old);
        json.Should().NotContainEquivalentOf("\"geometry\"");

        var restored = CanonicalJson.Deserialize<FamilyReference>(json);

        restored.Geometry.Should().BeNull();
        restored.Elements[0].Geometry.Should().BeNull();
        CanonicalJson.Serialize(restored).Should().Be(json);

        restored.Geometry = new();
        Comparer.Equals(old, restored).Should().BeFalse("an empty table says that geometry was read");
        CanonicalJson.Deserialize<FamilyReference>(CanonicalJson.Serialize(restored)).Geometry.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void A_new_model_is_stamped_with_the_current_schema_version()
    {
        new FamilyReference().SchemaVersion.Should().Be(SchemaVersions.Current);
        SchemaVersions.Current.Should().Be(2);
    }

    /// <summary>
    /// The v1 model must not drag a Revit assembly into the package. This assembly is loaded into
    /// add-ins targeting five different Revit releases inside one shared net48 AppDomain
    /// (docs/VISION.md), and a binding to any single one of them would be fatal there — but
    /// invisible in a headless test run unless something checks.
    /// </summary>
    [Fact]
    public void The_model_assembly_references_nothing_from_autodesk()
    {
        var referenced = typeof(FamilyReference).Assembly.GetReferencedAssemblies();

        referenced.Should().NotContain(
            name => name.Name != null && name.Name.StartsWith("Autodesk", StringComparison.OrdinalIgnoreCase),
            "sRvt.Model must stay Revit-free");
    }

    [Fact]
    public void What_a_narrower_capture_was_asked_for_round_trips_and_a_full_one_writes_nothing()
    {
        CanonicalJson.Serialize(new FamilyReference()).Should().NotContain("scope");

        var family = new FamilyReference
        {
            Scope = new CaptureScope
            {
                AllElements = true, Geometry = GeometryLevels.Summary,
                Selection = new ScopeSelection { Classes = new() { "Autodesk.Revit.DB.Dimension" } }
            }
        };
        var read = CanonicalJson.Deserialize<FamilyReference>(CanonicalJson.Serialize(family));

        read.Scope.Should().BeEquivalentTo(family.Scope);
        FamilyReferenceComparer.Instance.Equals(family, read).Should().BeTrue();
        read.Scope!.Geometry = GeometryLevels.None;
        FamilyReferenceComparer.Instance.Equals(family, read).Should().BeFalse();
    }
}
