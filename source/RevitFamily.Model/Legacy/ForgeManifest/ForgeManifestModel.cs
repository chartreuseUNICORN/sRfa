using System.Collections.Generic;

namespace RevitFamily.Legacy.ForgeManifest;

// The FamilyForge `family.json` 0.1.0 read model, ported verbatim from
// RevitForge\platform\source\FamilyForge.Core\Models\. Files already exist on disk and in vault
// commits, so this shape must keep loading forever (docs/VISION.md — "Readers are permissive,
// writers are strict"). It is a READ model only: nothing writes 0.1.0 any more.
//
// Kept as records with `required`/`init` exactly as FamilyForge declared them, so the ported
// determinism tests exercise the same types they always did. PolySharp backfills the language
// support on netstandard2.0 at compile time only. Schema v1's own POCOs are mutable classes;
// that difference is intentional and does not apply here.
//
// Deliberately NOT ported: FamilyDescriptor (a vault concept — which directory holds which
// family, not a format concept), and TestRun / FamilyTestSuite / AssertionResult /
// AssertionStatus (RfaTest owns the test-result vocabulary).

/// <summary>Root of a FamilyForge <c>family.json</c> manifest, schema 0.1.0.</summary>
public sealed record FamilyMetadata
{
    public const string CurrentSchemaVersion = "0.1.0";

    public required string SchemaVersion { get; init; }
    public required string FamilyName { get; init; }
    public required string Category { get; init; }
    public required int CategoryId { get; init; }
    public required string FilePath { get; init; }
    public required IReadOnlyList<ParameterSpec> Parameters { get; init; }
    public required IReadOnlyList<FamilyTypeSpec> Types { get; init; }
    public required IReadOnlyList<ConnectorSpec> Connectors { get; init; }
    public required IReadOnlyList<NestedFamilyRef> NestedFamilies { get; init; }
    public required IReadOnlyList<SharedParameterRef> SharedParameters { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
}

/// <summary>A family parameter definition. <c>IsReporting</c> has no famref equivalent and is
/// one of the fields schema v1 adopts from this model.</summary>
public sealed record ParameterSpec
{
    public required string Name { get; init; }
    public required string DataType { get; init; }
    public required string ParameterGroup { get; init; }
    public required string StorageType { get; init; }
    public required bool IsInstance { get; init; }
    public required bool IsShared { get; init; }
    public required bool IsReporting { get; init; }
    public string? Formula { get; init; }
    public string? SharedParameterGuid { get; init; }
}

/// <summary>One family type and its parameter values.</summary>
public sealed record FamilyTypeSpec
{
    public required string Name { get; init; }
    public required IReadOnlyDictionary<string, FamilyParameterValue> ParameterValues { get; init; }
}

/// <summary>A parameter's value, with typed slots mirroring Revit's StorageType.</summary>
public sealed record FamilyParameterValue
{
    public required string StorageType { get; init; }
    public string? StringValue { get; init; }
    public double? DoubleValue { get; init; }
    public int? IntegerValue { get; init; }
    public int? ElementIdValue { get; init; }
}

/// <summary>
/// A connector, flat. Note it carries no parameter associations, which is why schema v1 keeps
/// FamilyDiff's ElementSnapshot shape for connectors and folds these fields in as values
/// instead (docs/PLAN.md) — RfaTest's ConnectorParamAssociated requirement needs the
/// association data this shape cannot express.
/// </summary>
public sealed record ConnectorSpec
{
    public required string Domain { get; init; }
    public required string Direction { get; init; }
    public required string SystemClassification { get; init; }
    public required string Shape { get; init; }
}

/// <summary>A shared parameter binding, typed. Adopted into schema v1.</summary>
public sealed record SharedParameterRef
{
    public required string Name { get; init; }
    public required string Guid { get; init; }
    public required string DataType { get; init; }
    public required string ParameterGroup { get; init; }
}

/// <summary>A nested family reference, typed. Adopted into schema v1.</summary>
public sealed record NestedFamilyRef
{
    public required string Name { get; init; }
    public required string Category { get; init; }
}
