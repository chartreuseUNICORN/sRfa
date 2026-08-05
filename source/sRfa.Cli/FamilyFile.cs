using System.Text.Json;
using sRfa.Legacy;
using sRfa.Serialization;

namespace sRfa.Cli;

/// <summary>The on-disk format a file was recognised as.</summary>
internal enum FamilyFileFormat
{
    /// <summary>Canonical schema v1, or a famref sidecar (v1–v4) — both read through FamRefReader.</summary>
    FamRef,

    /// <summary>A FamilyForge <c>family.json</c> manifest, schema "0.1.0".</summary>
    ForgeManifest
}

/// <summary>Loads a family file of either supported format, detecting the format from the document rather than the file name.</summary>
internal static class FamilyFile
{
    /// <summary>Read a family file, detecting its format.</summary>
    /// <exception cref="FileNotFoundException">The path does not exist.</exception>
    /// <exception cref="JsonException">The file is not JSON, or is neither supported format.</exception>
    public static (FamilyReference Family, FamilyFileFormat Format) Read(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"No such file: {path}", path);

        string json = CanonicalJson.ReadText(path);
        FamilyFileFormat format = Detect(json);

        FamilyReference family = format == FamilyFileFormat.ForgeManifest
            ? ForgeManifestReader.Read(json)
            : FamRefReader.Read(json);

        return (family, format);
    }

    private static FamilyFileFormat Detect(string json)
    {
        using var document = JsonDocument.Parse(json);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("A family document must be a JSON object.");

        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            if (!string.Equals(property.Name, "SchemaVersion", StringComparison.OrdinalIgnoreCase))
                continue;

            return property.Value.ValueKind switch
            {
                JsonValueKind.String => FamilyFileFormat.ForgeManifest,
                JsonValueKind.Number => FamilyFileFormat.FamRef,
                _ => throw new JsonException(
                    $"SchemaVersion is {property.Value.ValueKind}, which matches neither supported "
                    + "format: famref writes a number, a FamilyForge manifest writes a string.")
            };
        }

        throw new JsonException(
            "This document has no SchemaVersion property, so it is neither a famref sidecar nor a "
            + "FamilyForge manifest.");
    }
}
