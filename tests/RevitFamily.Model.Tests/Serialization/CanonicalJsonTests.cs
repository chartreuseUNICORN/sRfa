using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using RevitFamily.Legacy.ForgeManifest;
using RevitFamily.Serialization;

// `NestedFamilyRef` and `SharedParameterRef` exist in both models: schema v1 adopted those two
// names from the 0.1.0 manifest. Inside a `RevitFamily.*` namespace the v1 types win name lookup
// over a using directive, so the legacy ones have to be named explicitly. Aliasing beats
// renaming the v1 types — those are the primary API and docs/PLAN.md names them.
using ForgeNestedFamilyRef = RevitFamily.Legacy.ForgeManifest.NestedFamilyRef;
using ForgeSharedParameterRef = RevitFamily.Legacy.ForgeManifest.SharedParameterRef;

namespace RevitFamily.Model.Tests.Serialization;

/// <summary>
/// Ported from <c>FamilyForge.Core.Tests\Manifest\CanonicalJsonSerializerTests.cs</c>, plus the
/// guards marked below that FamilyForge did not have.
/// </summary>
public class CanonicalJsonTests
{
    private static FamilyMetadata CreateSampleMetadata() => new()
    {
        SchemaVersion = FamilyMetadata.CurrentSchemaVersion,
        FamilyName = "TestFamily",
        Category = "OST_GenericAnnotation",
        CategoryId = -2000150,
        FilePath = "families/TestFamily/TestFamily.rfa",
        Parameters = new List<ParameterSpec>
        {
            new()
            {
                Name = "Width",
                DataType = "autodesk.spec.aec:length-2.0.0",
                ParameterGroup = "autodesk.parameter.group:dimensions-1.0.0",
                StorageType = "Double",
                IsInstance = true,
                IsShared = false,
                IsReporting = false,
                Formula = null
            },
            new()
            {
                Name = "Height",
                DataType = "autodesk.spec.aec:length-2.0.0",
                ParameterGroup = "autodesk.parameter.group:dimensions-1.0.0",
                StorageType = "Double",
                IsInstance = true,
                IsShared = false,
                IsReporting = false,
                Formula = "Width * 2"
            }
        },
        Types = new List<FamilyTypeSpec>
        {
            new()
            {
                Name = "Standard",
                ParameterValues = new Dictionary<string, FamilyParameterValue>
                {
                    ["Width"] = new() { StorageType = "Double", DoubleValue = 0.5 },
                    ["Height"] = new() { StorageType = "Double", DoubleValue = 1.0 }
                }
            }
        },
        Connectors = new List<ConnectorSpec>(),
        NestedFamilies = new List<ForgeNestedFamilyRef>(),
        SharedParameters = new List<ForgeSharedParameterRef>(),
        Warnings = new List<string>()
    };

    [Fact]
    public void Serialize_twice_produces_identical_output()
    {
        var metadata = CreateSampleMetadata();

        var first = CanonicalJson.Serialize(metadata);
        var second = CanonicalJson.Serialize(metadata);

        second.Should().Be(first);
    }

    [Fact]
    public void Serialize_produces_sorted_keys()
    {
        var metadata = CreateSampleMetadata();
        var json = CanonicalJson.Serialize(metadata);
        var lines = json.Split('\n');

        var topLevelKeys = new List<string>();
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("\"") && line.StartsWith("  \"") && !line.StartsWith("    \""))
            {
                var key = trimmed.Split('"')[1];
                topLevelKeys.Add(key);
            }
        }

        topLevelKeys.Should().BeInAscendingOrder();
    }

    [Fact]
    public void Serialize_uses_lf_line_endings()
    {
        var json = CanonicalJson.Serialize(CreateSampleMetadata());

        json.Should().NotContain("\r\n");
        json.Should().Contain("\n");
    }

    [Fact]
    public void Serialize_ends_with_trailing_newline()
    {
        CanonicalJson.Serialize(CreateSampleMetadata()).Should().EndWith("\n");
    }

    [Fact]
    public void Serialize_omits_null_values()
    {
        var json = CanonicalJson.Serialize(CreateSampleMetadata());

        json.Should().NotContain("\"formula\": null");
        json.Should().NotContain("\"sharedParameterGuid\": null");
    }

    [Fact]
    public void Serialize_uses_camelCase_property_names()
    {
        var json = CanonicalJson.Serialize(CreateSampleMetadata());

        json.Should().Contain("\"familyName\":");
        json.Should().Contain("\"schemaVersion\":");
        json.Should().Contain("\"categoryId\":");
        json.Should().NotContain("\"FamilyName\":");
    }

    [Fact]
    public void Deserialize_round_trips_correctly()
    {
        var original = CreateSampleMetadata();
        var json = CanonicalJson.Serialize(original);
        var deserialized = CanonicalJson.Deserialize<FamilyMetadata>(json);

        deserialized.FamilyName.Should().Be(original.FamilyName);
        deserialized.Category.Should().Be(original.Category);
        deserialized.CategoryId.Should().Be(original.CategoryId);
        deserialized.Parameters.Should().HaveCount(original.Parameters.Count);
        deserialized.Types.Should().HaveCount(original.Types.Count);
    }

    [Fact]
    public void Deserialize_then_reserialize_produces_identical_json()
    {
        var original = CreateSampleMetadata();
        var json1 = CanonicalJson.Serialize(original);
        var deserialized = CanonicalJson.Deserialize<FamilyMetadata>(json1);
        var json2 = CanonicalJson.Serialize(deserialized);

        json2.Should().Be(json1);
    }

    // ---- guards with no FamilyForge equivalent ----

    private sealed class NonNullableDoubleHolder
    {
        public double Value { get; set; }
        public double? Nullable { get; set; }
    }

    /// <summary>
    /// The ported converter is <c>JsonConverter&lt;double?&gt;</c> and therefore never sees a
    /// non-nullable <c>double</c>. Every double in both legacy models is nullable, so the gap
    /// was invisible — but it would silently drop G17 formatting the moment schema v1 declared
    /// a plain <c>double</c>, and take byte-identity with it.
    /// </summary>
    [Fact]
    public void Non_nullable_double_is_also_written_as_invariant_g17()
    {
        // The value has to DISCRIMINATE, or this test passes with no converter registered at
        // all. 0.1 + 0.2 does not: shortest-round-trip and G17 both give "0.30000000000000004".
        // 0.1 does: shortest gives "0.1", G17 gives "0.10000000000000001".
        const double discriminating = 0.1;
        var expected = discriminating.ToString("G17", CultureInfo.InvariantCulture);
        expected.Should().Be("0.10000000000000001",
            "if this ever equals the shortest-round-trip form the test stops proving anything");

        var holder = new NonNullableDoubleHolder { Value = discriminating, Nullable = discriminating };

        var json = CanonicalJson.Serialize(holder);

        json.Should().Contain("\"value\": " + expected,
            "a non-nullable double must go through the invariant G17 converter too");
        json.Should().Contain("\"nullable\": " + expected,
            "the non-nullable slot must format identically to the nullable one");
    }

    /// <summary>
    /// Locale independence is asserted by FamilyForge's design comments but never actually
    /// exercised. Under a comma-decimal culture an unguarded double writer emits "0,5", which
    /// is not even valid JSON.
    /// </summary>
    [Fact]
    public void Serialize_is_unaffected_by_the_current_culture()
    {
        var metadata = CreateSampleMetadata();

        var original = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            var invariant = CanonicalJson.Serialize(metadata);

            // de-DE uses ',' as the decimal separator.
            Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
            var german = CanonicalJson.Serialize(metadata);

            german.Should().Be(invariant);
            german.Should().NotContain("0,5");
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }
    }

    /// <summary>
    /// Ordinal ordering, not culture-aware ordering. These keys sort differently under a
    /// linguistic comparison, so a machine with a different locale would otherwise produce a
    /// different byte sequence for the same model.
    /// </summary>
    [Fact]
    public void Key_ordering_is_ordinal_not_linguistic()
    {
        var holder = new Dictionary<string, int>
        {
            ["a"] = 1,
            ["B"] = 2,
            ["_x"] = 3,
            ["A"] = 4
        };

        var json = CanonicalJson.Serialize(holder);

        // Ordinal: 'A'(65) < 'B'(66) < '_'(95) < 'a'(97).
        json.IndexOf("\"A\"", System.StringComparison.Ordinal)
            .Should().BeLessThan(json.IndexOf("\"B\"", System.StringComparison.Ordinal));
        json.IndexOf("\"B\"", System.StringComparison.Ordinal)
            .Should().BeLessThan(json.IndexOf("\"_x\"", System.StringComparison.Ordinal));
        json.IndexOf("\"_x\"", System.StringComparison.Ordinal)
            .Should().BeLessThan(json.IndexOf("\"a\"", System.StringComparison.Ordinal));
    }

    /// <summary>Array order carries meaning and must survive the sort untouched.</summary>
    [Fact]
    public void Array_order_is_preserved()
    {
        var json = CanonicalJson.Serialize(new { items = new[] { "z", "m", "a" } });

        json.IndexOf("\"z\"", System.StringComparison.Ordinal)
            .Should().BeLessThan(json.IndexOf("\"m\"", System.StringComparison.Ordinal));
        json.IndexOf("\"m\"", System.StringComparison.Ordinal)
            .Should().BeLessThan(json.IndexOf("\"a\"", System.StringComparison.Ordinal));
    }

    /// <summary>
    /// Legacy famref JSON is PascalCase; canonical output is camelCase. One reader has to
    /// accept both, which is what <c>PropertyNameCaseInsensitive</c> buys.
    /// </summary>
    [Fact]
    public void Deserialize_accepts_pascal_case_input()
    {
        const string pascal = """
            {
              "SchemaVersion": "0.1.0",
              "FamilyName": "PascalFamily",
              "Category": "OST_GenericModel",
              "CategoryId": -2000151,
              "FilePath": "x.rfa",
              "Parameters": [],
              "Types": [],
              "Connectors": [],
              "NestedFamilies": [],
              "SharedParameters": [],
              "Warnings": []
            }
            """;

        var metadata = CanonicalJson.Deserialize<FamilyMetadata>(pascal);

        metadata.FamilyName.Should().Be("PascalFamily");
        metadata.CategoryId.Should().Be(-2000151);
    }
}
