using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt.Legacy;

/// <summary>
/// Reads FamilyDiff <c>.famref.json</c> sidecars, schema v1 through v4, and promotes them to
/// schema v1 of the canonical format.
/// </summary>
/// <remarks>
/// <para>
/// There is no separate famref read model, and that is not a shortcut. The famref schema was
/// purely additive — v2 added elements, v3 the family category, v4 dimensions — and canonical
/// schema v1 is a superset of famref v4. So an older sidecar simply leaves the members it never
/// had at their defaults, which is what FamilyDiff's own reader has always relied on. The two
/// things that make it work are case-insensitive property matching (famref is PascalCase, written
/// by Newtonsoft; canonical output is camelCase) and pre-initialized collections.
/// </para>
/// <para>
/// <b>Note the version-number collision.</b> "Schema v1" means two different things: the oldest
/// famref, and the current canonical format. It is harmless, because a famref v1 document is a
/// valid canonical v1 document — the formats are genuinely nested, and reading either way
/// produces the same model. It does mean this reader cannot tell you which one it was handed, and
/// <see cref="Read"/> promotes 1 to 1 as a no-op.
/// </para>
/// </remarks>
public static class FamRefReader
{
    /// <summary>The sidecar file extension FamilyDiff writes.</summary>
    public const string SidecarExtension = ".famref.json";

    /// <summary>Read a famref document and promote it to schema v1.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
    /// <exception cref="JsonException">
    /// The text is not valid JSON, or carries no usable <c>SchemaVersion</c>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The document declares a famref version this library does not read.
    /// </exception>
    public static FamilyReference Read(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        var declared = JsonDependencies.Guard(() => ReadDeclaredVersion(json));

        if (declared < 1 || declared > SchemaVersions.LegacyFamRefMax)
        {
            throw new NotSupportedException(
                $"famref schema v{declared.ToString(CultureInfo.InvariantCulture)} is not readable "
                + $"by this library, which reads v1 through v{SchemaVersions.LegacyFamRefMax.ToString(CultureInfo.InvariantCulture)}. "
                + "A newer sidecar needs a newer sRvt.");
        }

        var reference = CanonicalJson.Deserialize<FamilyReference>(json);

        Normalize(reference);
        RecordPromotionCoverage(reference, declared);
        reference.SchemaVersion = SchemaVersions.Current;
        return reference;
    }

    /// <summary>
    /// State which of the promoted document's empty collections are "unknown" rather than "none".
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is what makes promoting to schema v2 honest. Under v2 an empty collection is a positive
    /// claim that the family has none of that thing — but a famref v1 has no
    /// <c>Elements</c> because the format had no such field in 2019, not because the family was
    /// empty. Stamping v2 on it without saying so would convert a gap in an old format into a
    /// factual assertion about a family, which is precisely the inference the relation-baseline gate
    /// was removed for.
    /// </para>
    /// <para>
    /// The famref schema was additive, so what a document could carry is a function of its declared
    /// version: v2 added elements, v3 the category, v4 dimensions. Three fields no famref version
    /// ever carried are reported regardless.
    /// </para>
    /// </remarks>
    private static void RecordPromotionCoverage(FamilyReference reference, int declared)
    {
        var missing = new List<string>();

        if (declared < 2) missing.Add("Elements");
        if (declared < 3) missing.Add("Category");
        if (declared < 4) missing.Add("Dimensions");

        if (missing.Count > 0)
        {
            reference.Warnings.Add(
                "Promoted from famref v"
                + declared.ToString(CultureInfo.InvariantCulture)
                + " (sRfa.Legacy): that schema had no "
                + string.Join(", ", missing)
                + " field, so those are unknown here rather than empty. Do not read them as absences.");
        }

        reference.Warnings.Add(
            "Promoted from famref (sRfa.Legacy): the famref schema never carried NestedFamilies, "
            + "SharedParameters or ParameterDef.IsReporting, so those are unknown here rather than "
            + "empty.");
    }

    /// <summary>Read a famref sidecar from disk and promote it to schema v1.</summary>
    public static FamilyReference ReadFile(string path) => Read(CanonicalJson.ReadText(path));

    /// <summary>
    /// Pull <c>SchemaVersion</c> out of the raw document before deserializing.
    /// </summary>
    /// <remarks>
    /// Reading it from the deserialized object instead would be wrong in two ways. An absent
    /// property would silently take the model's default of
    /// <see cref="SchemaVersions.Current"/> — the reader would invent a version the file never
    /// claimed. And a FamilyForge manifest, whose <c>schemaVersion</c> is the string "0.1.0",
    /// would fail deep inside System.Text.Json with a message about a token type rather than the
    /// one thing the caller needs to know: they reached for the wrong reader.
    /// </remarks>
    private static int ReadDeclaredVersion(string json)
    {
        using var document = JsonDocument.Parse(json);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("A famref document must be a JSON object.");

        if (!TryGetPropertyIgnoreCase(document.RootElement, "SchemaVersion", out var version))
        {
            throw new JsonException(
                "This document has no SchemaVersion property, so it is not a famref sidecar.");
        }

        if (version.ValueKind == JsonValueKind.String)
        {
            throw new JsonException(
                $"SchemaVersion is the string \"{version.GetString()}\", not a number. This looks "
                + "like a FamilyForge family.json manifest — read it with ForgeManifestReader.");
        }

        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var declared))
            throw new JsonException("SchemaVersion must be an integer.");

        return declared;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        // JsonDocument has no case-insensitive lookup, and famref is PascalCase while canonical
        // output is camelCase — both have to resolve here.
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Replace null collections with empty ones.
    /// </summary>
    /// <remarks>
    /// An <i>absent</i> property never needs this — System.Text.Json leaves the field initializer
    /// alone, which is the whole reason v1–v3 sidecars load without migration code. An
    /// <i>explicit</i> <c>null</c> does: FamilyDiff serializes with Newtonsoft's
    /// <c>NullValueHandling.Include</c>, so a reference whose list was null writes the key with a
    /// null value, and System.Text.Json faithfully assigns that null over the initializer.
    /// Consumers should not have to defend against that.
    /// </remarks>
    private static void Normalize(FamilyReference reference)
    {
        reference.Parameters ??= new List<ParameterDef>();
        reference.Types ??= new List<FamilyTypeSnapshot>();
        reference.Elements ??= new List<ElementSnapshot>();
        reference.Dimensions ??= new List<DimensionSnapshot>();
        reference.NestedFamilies ??= new List<NestedFamilyRef>();
        reference.SharedParameters ??= new List<SharedParameterRef>();
        reference.SizeTables ??= new List<SizeTableSnapshot>();
        reference.Warnings ??= new List<string>();

        foreach (var type in reference.Types)
        {
            if (type is null) continue;
            type.Values ??= new Dictionary<string, ParameterValue>();
        }

        foreach (var element in reference.Elements)
        {
            if (element is null) continue;
            element.Values ??= new Dictionary<string, ParameterValue>();
            element.Associations ??= new Dictionary<string, string>();
        }

        foreach (var dimension in reference.Dimensions)
        {
            if (dimension is null) continue;
            dimension.Endpoints ??= new List<RelationEndpoint>();
        }
    }
}
