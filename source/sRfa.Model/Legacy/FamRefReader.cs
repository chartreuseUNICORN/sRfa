using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using sRfa.Serialization;

namespace sRfa.Legacy;

/// <summary>
/// Reads FamilyDiff <c>.famref.json</c> sidecars, schema v1 through v4, and promotes them to
/// schema v1 of the canonical format.
/// </summary>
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

        var declared = ReadDeclaredVersion(json);

        if (declared < 1 || declared > SchemaVersions.LegacyFamRefMax)
        {
            throw new NotSupportedException(
                $"famref schema v{declared.ToString(CultureInfo.InvariantCulture)} is not readable "
                + $"by this library, which reads v1 through v{SchemaVersions.LegacyFamRefMax.ToString(CultureInfo.InvariantCulture)}. "
                + "A newer sidecar needs a newer sRfa.");
        }

        var reference = CanonicalJson.Deserialize<FamilyReference>(json);

        Normalize(reference);
        RecordPromotionCoverage(reference, declared);
        reference.SchemaVersion = SchemaVersions.Current;
        return reference;
    }

    /// <summary>State which of the promoted document's empty collections are "unknown" rather than "none".</summary>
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

    /// <summary>Pulls <c>SchemaVersion</c> out of the raw document before deserializing.</summary>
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

    /// <summary>Replaces explicit null collections (from Newtonsoft's NullValueHandling.Include) with empty ones.</summary>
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
