using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using sRvt.Legacy.ForgeManifest;
using sRvt.Serialization;

// `NestedFamilyRef` and `SharedParameterRef` name a type in both models — schema v1 adopted both
// names from the 0.1.0 manifest. Inside a `sRvt.*` namespace the v1 types win name lookup
// over the using directive above, so the legacy ones must be named explicitly. Both are in scope
// in this file by definition; the aliases keep every use site unambiguous on sight.
using ForgeNestedFamilyRef = sRvt.Legacy.ForgeManifest.NestedFamilyRef;
using ForgeSharedParameterRef = sRvt.Legacy.ForgeManifest.SharedParameterRef;

namespace sRvt.Legacy;

/// <summary>
/// Reads FamilyForge <c>family.json</c> manifests, schema 0.1.0, and promotes them to schema v1.
/// </summary>
/// <remarks>
/// <para>
/// Unlike <see cref="FamRefReader"/>, this needs a real mapping layer: 0.1.0 is a different shape,
/// not an earlier version of the same one. The per-field decisions and what each one costs are
/// tabulated in docs/PLAN.md, "Legacy field decisions". Two are worth repeating here because they
/// are lossy and silent:
/// </para>
/// <para>
/// <b>Connectors lose their identity.</b> 0.1.0 recorded no name and no unique id for a connector,
/// so this synthesizes a name from the domain and a 1-based index. A famref-sourced model names
/// the same connector "Hvac connector 1" from Revit's own element name and carries its
/// <c>UniqueId</c>. Connector-level matching between a promoted manifest and a famref capture
/// therefore cannot work. That is a limitation of what 0.1.0 captured, not something a mapping
/// can repair.
/// </para>
/// <para>
/// <b>0.1.0's connector "direction" is not FamilyDiff's "Flow Direction".</b> It is a geometric
/// vector — "(0.000000000, -1.000000000, 0.000000000)" — where FamilyDiff's key of that name holds
/// an in/out flow enum. They are mapped to distinct keys on purpose; equating them by name would
/// have produced a diff that silently compares a vector against an enum.
/// </para>
/// </remarks>
public static class ForgeManifestReader
{
    /// <summary>Read a 0.1.0 manifest and promote it to schema v1.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
    /// <exception cref="JsonException">The text is not valid JSON or carries no schemaVersion.</exception>
    /// <exception cref="NotSupportedException">The document declares a version this library does not read.</exception>
    public static FamilyReference Read(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        JsonDependencies.Guard(() =>
        {
            RequireSupportedVersion(json);
            return true;
        });
        return Promote(CanonicalJson.Deserialize<FamilyMetadata>(json));
    }

    /// <summary>Read a 0.1.0 manifest from disk and promote it to schema v1.</summary>
    public static FamilyReference ReadFile(string path) => Read(CanonicalJson.ReadText(path));

    /// <summary>Map an already-deserialized 0.1.0 manifest onto the schema v1 model.</summary>
    public static FamilyReference Promote(FamilyMetadata metadata)
    {
        if (metadata is null) throw new ArgumentNullException(nameof(metadata));

        var reference = new FamilyReference
        {
            SchemaVersion = SchemaVersions.Current,
            FamilyName = metadata.FamilyName,
            SourcePath = metadata.FilePath,
            Category = metadata.Category,
            CategoryId = metadata.CategoryId,

            // 0.1.0 recorded neither. Left null rather than defaulted, so a consumer can tell
            // "not captured" from a real value — see FamilyReference.CapturedUtc.
            RevitVersion = null,
            CapturedUtc = null
        };

        if (metadata.Parameters != null)
        {
            foreach (var spec in metadata.Parameters)
            {
                if (spec is null) continue;
                reference.Parameters.Add(new ParameterDef
                {
                    Name = spec.Name,
                    DataTypeId = spec.DataType,
                    GroupTypeId = spec.ParameterGroup,
                    StorageType = spec.StorageType,
                    IsInstance = spec.IsInstance,
                    IsShared = spec.IsShared,
                    IsReporting = spec.IsReporting,
                    Formula = spec.Formula,
                    SharedGuid = spec.SharedParameterGuid,

                    // 0.1.0 never captured built-in parameter identity.
                    BuiltInId = null
                });
            }
        }

        if (metadata.Types != null)
        {
            foreach (var type in metadata.Types)
            {
                if (type is null) continue;

                var snapshot = new FamilyTypeSnapshot { Name = type.Name };

                if (type.ParameterValues != null)
                {
                    foreach (var entry in type.ParameterValues)
                    {
                        snapshot.Values[entry.Key] = PromoteValue(entry.Value);
                    }
                }

                reference.Types.Add(snapshot);
            }
        }

        if (metadata.Connectors != null)
        {
            var index = 0;
            foreach (var connector in metadata.Connectors)
            {
                index++;
                if (connector is null) continue;
                reference.Elements.Add(PromoteConnector(connector, index));
            }
        }

        if (metadata.NestedFamilies != null)
        {
            foreach (var nested in metadata.NestedFamilies)
            {
                if (nested is null) continue;
                reference.NestedFamilies.Add(PromoteNested(nested));
            }
        }

        if (metadata.SharedParameters != null)
        {
            foreach (var shared in metadata.SharedParameters)
            {
                if (shared is null) continue;
                reference.SharedParameters.Add(PromoteShared(shared));
            }
        }

        if (metadata.Warnings != null)
        {
            reference.Warnings.AddRange(metadata.Warnings);
        }

        RecordPromotionCoverage(reference);
        return reference;
    }

    /// <summary>
    /// State which of the promoted manifest's empty collections are "unknown" rather than "none".
    /// </summary>
    /// <remarks>
    /// Required by schema v2, under which an empty collection is a positive claim that the family
    /// has none of that thing. A 0.1.0 manifest recorded connectors but no reference planes,
    /// materials or geometry, and no dimensions at all — so its <c>Elements</c> is partial and its
    /// <c>Dimensions</c> is unknown. Promoting to v2 without saying so would turn a gap in the 0.1.0
    /// format into an assertion about the family.
    /// </remarks>
    private static void RecordPromotionCoverage(FamilyReference reference)
    {
        reference.Warnings.Add(
            "Promoted from FamilyForge manifest " + SchemaVersions.LegacyForgeManifest
            + " (sRfa.Legacy): that format recorded connectors only, so Elements carries no "
            + "reference planes, materials or geometry forms - unknown here rather than absent.");
        reference.Warnings.Add(
            "Promoted from FamilyForge manifest " + SchemaVersions.LegacyForgeManifest
            + " (sRfa.Legacy): that format never carried dimensions or alignments, so Dimensions is "
            + "unknown here rather than empty.");
    }

    /// <summary>
    /// Map one 0.1.0 parameter value onto the v1 slots.
    /// </summary>
    /// <remarks>
    /// <c>storageType</c> is dropped. It duplicates <see cref="ParameterDef.StorageType"/>, and
    /// the duplication is verified rather than assumed: across all eight captured manifests, all
    /// 235 values, every key resolves to a parameter definition and every per-value storage type
    /// matches that definition's. <c>ForgeManifestReaderTests.Per_value_storage_type_is_redundant
    /// _in_every_golden</c> re-checks that on each run, so the day a manifest breaks the
    /// assumption the drop stops being silent.
    /// </remarks>
    private static ParameterValue PromoteValue(FamilyParameterValue? value)
    {
        if (value is null) return new ParameterValue();

        return new ParameterValue
        {
            AsDouble = value.DoubleValue,
            AsInteger = value.IntegerValue,
            AsString = value.StringValue,

            // v1 carries element ids as strings so the model needs no Revit types. Invariant
            // formatting, because a locale that groups digits would write "1,351,264".
            AsElementId = value.ElementIdValue?.ToString(CultureInfo.InvariantCulture),

            // 0.1.0 captured no human-readable form.
            Display = null
        };
    }

    private static ElementSnapshot PromoteConnector(ConnectorSpec connector, int oneBasedIndex)
    {
        var snapshot = new ElementSnapshot
        {
            Category = "Connector",

            // Synthetic. 0.1.0 captured no connector name; see the class remarks.
            Name = $"{connector.Domain} {oneBasedIndex.ToString(CultureInfo.InvariantCulture)}",
            UniqueId = null
        };

        // Keys chosen to match what FamilyDiff already writes for a connector element, so the two
        // sources line up where they genuinely mean the same thing.
        AddPseudoValue(snapshot, "Domain", connector.Domain);
        AddPseudoValue(snapshot, "System Classification", connector.SystemClassification);
        AddPseudoValue(snapshot, "Shape", connector.Shape);

        // NOT "Flow Direction" — this is a geometric vector, and FamilyDiff's key of that name
        // holds an in/out enum. See the class remarks.
        AddPseudoValue(snapshot, "Direction", connector.Direction);

        return snapshot;
    }

    private static void AddPseudoValue(ElementSnapshot snapshot, string key, string? value)
    {
        if (value is null) return;
        snapshot.Values[key] = new ParameterValue { AsString = value, Display = value };
    }

    private static NestedFamilyRef PromoteNested(ForgeNestedFamilyRef nested) =>
        new NestedFamilyRef { Name = nested.Name, Category = nested.Category };

    private static SharedParameterRef PromoteShared(ForgeSharedParameterRef shared) =>
        new SharedParameterRef
        {
            Name = shared.Name,
            Guid = shared.Guid,
            DataType = shared.DataType,
            ParameterGroup = shared.ParameterGroup
        };

    /// <summary>
    /// Check the declared version on the raw document, so that handing this reader a famref
    /// produces a message naming the right reader instead of a type-mismatch from deep inside
    /// System.Text.Json.
    /// </summary>
    private static void RequireSupportedVersion(string json)
    {
        using var document = JsonDocument.Parse(json);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("A family.json manifest must be a JSON object.");

        JsonElement version = default;
        var found = false;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (string.Equals(property.Name, "schemaVersion", StringComparison.OrdinalIgnoreCase))
            {
                version = property.Value;
                found = true;
                break;
            }
        }

        if (!found)
        {
            throw new JsonException(
                "This document has no schemaVersion property, so it is not a FamilyForge manifest.");
        }

        if (version.ValueKind == JsonValueKind.Number)
        {
            throw new JsonException(
                $"schemaVersion is the number {version.GetRawText()}, not a string. This looks like "
                + "a FamilyDiff .famref.json sidecar — read it with FamRefReader.");
        }

        if (version.ValueKind != JsonValueKind.String)
            throw new JsonException("schemaVersion must be a string.");

        var declared = version.GetString();
        if (!string.Equals(declared, SchemaVersions.LegacyForgeManifest, StringComparison.Ordinal))
        {
            throw new NotSupportedException(
                $"family.json schema \"{declared}\" is not readable by this library, which reads "
                + $"\"{SchemaVersions.LegacyForgeManifest}\".");
        }
    }
}
