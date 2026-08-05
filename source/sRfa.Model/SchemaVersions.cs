namespace sRfa;

/// <summary>Schema identifiers for the canonical family JSON and the two legacy formats it supersedes.</summary>
public static class SchemaVersions
{
    /// <summary>The unified canonical schema. Writers emit this and only this.</summary>
    public const int Current = 2;

    /// <summary>The first canonical schema.</summary>
    public const int FirstCanonical = 1;

    /// <summary>
    /// Highest FamilyDiff <c>.famref.json</c> schema this library reads. The famref schema is
    /// purely additive (v2 added elements, v3 the family category, v4 dimensions), so v1–v4 all
    /// deserialize into the current model with absent members left at their defaults.
    /// </summary>
    public const int LegacyFamRefMax = 4;

    /// <summary>
    /// The FamilyForge <c>family.json</c> manifest version this library reads.
    /// </summary>
    public const string LegacyForgeManifest = "0.1.0";
}
