// Revit-FREE POCOs: no Autodesk.* reference in this assembly, ever - it loads into add-ins targeting five Revit versions.
using System;
using System.Collections.Generic;

namespace sRfa;

/// <summary>
/// Serializable snapshot of a family document — the in-memory form of the canonical family JSON.
/// Envelope metadata plus parameter definitions, per-type value snapshots, element-level coverage,
/// and dimension/alignment relations.
/// </summary>
public class FamilyReference
{
    /// <summary>The schema this snapshot conforms to.</summary>
    public int SchemaVersion { get; set; } = SchemaVersions.Current;

    /// <summary>The family's name.</summary>
    public string? FamilyName { get; set; }

    /// <summary>Path of the <c>.rfa</c> this was captured from, as the capturing machine saw it.</summary>
    public string? SourcePath { get; set; }

    /// <summary>Revit release the capture ran under, e.g. "2024".</summary>
    public string? RevitVersion { get; set; }

    /// <summary>The family document's category display name. Null means the source did not record one.</summary>
    public string? Category { get; set; }

    /// <summary>The category's built-in integer id. Null if not recorded.</summary>
    public int? CategoryId { get; set; }

    /// <summary>When the capture ran. Must be <see cref="DateTimeKind.Utc"/>.</summary>
    public DateTime? CapturedUtc { get; set; }

    /// <summary>Parameter definitions for this family.</summary>
    public List<ParameterDef> Parameters { get; set; } = new List<ParameterDef>();

    /// <summary>The family's types, each with its own parameter values.</summary>
    public List<FamilyTypeSnapshot> Types { get; set; } = new List<FamilyTypeSnapshot>();

    /// <summary>
    /// Element-level snapshots: materials, images, nested family instances, connectors, reference
    /// planes, geometry forms. Empty on famref v1, which predates element coverage.
    /// </summary>
    public List<ElementSnapshot> Elements { get; set; } = new List<ElementSnapshot>();

    /// <summary>Dimension and alignment relations. Empty on famref v1–v3.</summary>
    public List<DimensionSnapshot> Dimensions { get; set; } = new List<DimensionSnapshot>();

    /// <summary>Typed nested-family summary from FamilyForge 0.1.0.</summary>
    public List<NestedFamilyRef> NestedFamilies { get; set; } = new List<NestedFamilyRef>();

    /// <summary>Typed shared-parameter bindings from FamilyForge 0.1.0.</summary>
    public List<SharedParameterRef> SharedParameters { get; set; } = new List<SharedParameterRef>();

    /// <summary>Family size lookup tables, captured as values rather than as a file reference.</summary>
    public List<SizeTableSnapshot> SizeTables { get; set; } = new List<SizeTableSnapshot>();

    /// <summary>Capture-time problems that were not severe enough to abandon the capture.</summary>
    public List<string> Warnings { get; set; } = new List<string>();
}

/// <summary>Definition and identity of one family parameter, independent of any type's value.</summary>
public class ParameterDef
{
    /// <summary>The parameter's name.</summary>
    public string? Name { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the parameter's data type. Null if unknown.</summary>
    public string? DataTypeId { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the parameter's group. Null if unknown.</summary>
    public string? GroupTypeId { get; set; }

    /// <summary>Whether this is an instance (vs. type) parameter.</summary>
    public bool IsInstance { get; set; }

    /// <summary>Formula string, or null when the parameter has no formula.</summary>
    public string? Formula { get; set; }

    /// <summary>Revit's StorageType enum name: "Double", "Integer", "String", "ElementId".</summary>
    public string? StorageType { get; set; }

    /// <summary>Whether this is a shared parameter.</summary>
    public bool IsShared { get; set; }

    /// <summary>Shared-parameter GUID in string form, or null when the parameter is not shared.</summary>
    public string? SharedGuid { get; set; }

    /// <summary>
    /// Built-in parameter identity (the <c>BuiltInParameter</c> enum name), or null when the
    /// parameter has family or shared origin.
    /// </summary>
    public string? BuiltInId { get; set; }

    /// <summary>Whether the parameter reports a dimension value rather than driving one. Null means not recorded.</summary>
    public bool? IsReporting { get; set; }

    /// <summary>
    /// Zero-based position of this parameter in the family's own parameter order. Null means not
    /// recorded.
    /// </summary>
    public int? Order { get; set; }
}

/// <summary>One family type: its name, and the value of every parameter keyed by parameter name.</summary>
public class FamilyTypeSnapshot
{
    /// <summary>The type's name.</summary>
    public string? Name { get; set; }

    /// <summary>Parameter values keyed by parameter name.</summary>
    public Dictionary<string, ParameterValue> Values { get; set; }
        = new Dictionary<string, ParameterValue>();
}

/// <summary>
/// A parameter's value for one type. The typed slots mirror Revit's StorageType and only the
/// matching one is populated; the rest stay null and are omitted from the JSON.
/// </summary>
public class ParameterValue
{
    /// <summary>Value when StorageType is Double.</summary>
    public double? AsDouble { get; set; }
    /// <summary>Value when StorageType is Integer.</summary>
    public int? AsInteger { get; set; }
    /// <summary>Value when StorageType is String.</summary>
    public string? AsString { get; set; }
    /// <summary>Value when StorageType is ElementId, carried as the integer id in string form.</summary>
    public string? AsElementId { get; set; }
    /// <summary>Invariant human-readable display form.</summary>
    public string? Display { get; set; }
}

/// <summary>
/// Snapshot of one element in the family document that is not itself a parameter: materials,
/// image types, nested family instances (document level only), connectors, reference planes and
/// geometry forms.
/// </summary>
public class ElementSnapshot
{
    /// <summary>Coverage category: "Material", "Image", "Nested Family", "Connector", and so on.</summary>
    public string? Category { get; set; }

    /// <summary>
    /// Display name. Nested family: "Family : Type". Connector: its description, or domain plus
    /// index when it has none.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>Revit's <c>Element.UniqueId</c> — stable identity across captures of one document.</summary>
    public string? UniqueId { get; set; }

    /// <summary>
    /// Revit's <c>ElementId</c> in string form, or null when the capture did not record one.
    /// Document-scoped and volatile: stable across saves of one document, but not across a reload
    /// into a project, a version upgrade, or a rebuild from this record.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is what makes a capture's references resolvable. An id-valued
    /// <see cref="ParameterValue.AsElementId"/> — a nested instance's type, its host, an element's
    /// design option — is a bare number that names some element in the same document; without this
    /// field nothing in the file says <i>which</i> captured element that is, so the reference is a
    /// dangling pointer and a retarget is indistinguishable from noise.
    /// </para>
    /// <para>
    /// <b>Typed as a string to match <see cref="ParameterValue.AsElementId"/>, deliberately.</b>
    /// Resolution is a lookup keyed by this field with an <c>AsElementId</c> for the key, so the two
    /// must be the same type or every lookup carries a parse that can fail. It also sidesteps the
    /// 2024 widening: <c>ElementId.Value</c> is 64-bit where <c>IntegerValue</c> was 32-bit, and the
    /// string form is identical either way.
    /// </para>
    /// </remarks>
    public string? ElementId { get; set; }

    /// <summary>Parameter and pseudo-property values, keyed by display name.</summary>
    public Dictionary<string, ParameterValue> Values { get; set; }
        = new Dictionary<string, ParameterValue>();

    /// <summary>
    /// Parameter associations for connectors and nested instances: value key → the family
    /// parameter that element parameter is associated with. An absent key means no association.
    /// </summary>
    public Dictionary<string, string> Associations { get; set; }
        = new Dictionary<string, string>();
}

/// <summary>
/// Snapshot of one dimension or alignment constraint. Alignments are dimension elements with zero
/// segments and two references; regular dimensions carry segments and an optional labelling
/// family parameter.
/// </summary>
public class DimensionSnapshot
{
    /// <summary>Revit's <c>Element.UniqueId</c> — stable identity across captures.</summary>
    public string? UniqueId { get; set; }

    /// <summary>
    /// Revit's <c>ElementId</c> in string form, or null when not recorded. A dimension is an
    /// element and carries one; see <see cref="ElementSnapshot.ElementId"/> for why it is a string
    /// and how far its stability extends.
    /// </summary>
    public string? ElementId { get; set; }

    /// <summary>"Dimension" or "Alignment".</summary>
    public string? Kind { get; set; }

    /// <summary><c>DimensionStyleType</c> enum name, e.g. "Linear". Null when unknown.</summary>
    public string? StyleType { get; set; }

    /// <summary>Name of the labelling family parameter, or null when the dimension is unlabelled.</summary>
    public string? Label { get; set; }

    /// <summary>Whether the dimension is locked.</summary>
    public bool IsLocked { get; set; }

    /// <summary>Equality (EQ) constraint state; null when the dimension does not support one.</summary>
    public bool? AreSegmentsEqual { get; set; }

    /// <summary>Number of segments.</summary>
    public int SegmentCount { get; set; }

    /// <summary>Internal-unit value, single-segment dimensions only; null otherwise.</summary>
    public double? Value { get; set; }

    /// <summary>Units-aware display string for <see cref="Value"/>, or null.</summary>
    public string? ValueString { get; set; }

    /// <summary>The dimension's endpoints.</summary>
    public List<RelationEndpoint> Endpoints { get; set; } = new List<RelationEndpoint>();
}

/// <summary>
/// One endpoint of a dimension or alignment: the stable geometric reference, plus the resolved
/// element's identity so the diff can still match endpoints when the stable-reference
/// representation drifts between captures.
/// </summary>
public class RelationEndpoint
{
    /// <summary><c>Reference.ConvertToStableRepresentation</c> output, or null when unavailable.</summary>
    public string? StableReference { get; set; }

    /// <summary>UniqueId of the resolved element.</summary>
    public string? ElementUniqueId { get; set; }
    /// <summary><c>ElementId</c> of the resolved element in string form, or null when not recorded.</summary>
    public string? ElementId { get; set; }

    /// <summary>Name of the resolved element.</summary>
    public string? ElementName { get; set; }
    /// <summary>Category of the resolved element.</summary>
    public string? ElementCategory { get; set; }

    /// <summary><c>ElementReferenceType</c> enum name, or null.</summary>
    public string? ReferenceType { get; set; }

    /// <summary>
    /// What this endpoint lands on: <c>"ReferencePlane"</c>, <c>"NamedElement"</c>,
    /// <c>"Geometry"</c> or <c>"Unresolved"</c>. Null means the capture did not classify it.
    /// </summary>
    public string? Anchor { get; set; }
}

/// <summary>A nested family reference, as FamilyForge 0.1.0 recorded it: name and category only.</summary>
public class NestedFamilyRef
{
    /// <summary>The nested family's name.</summary>
    public string? Name { get; set; }
    /// <summary>The nested family's category.</summary>
    public string? Category { get; set; }
}

/// <summary>A shared-parameter binding, as FamilyForge 0.1.0 recorded it.</summary>
public class SharedParameterRef
{
    /// <summary>The parameter's name.</summary>
    public string? Name { get; set; }

    /// <summary>The shared parameter's GUID in string form.</summary>
    public string? Guid { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the parameter's data type.</summary>
    public string? DataType { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the parameter's group.</summary>
    public string? ParameterGroup { get; set; }
}

/// <summary>One family size lookup table: its typed column headers and its cells, row-major.</summary>
public class SizeTableSnapshot
{
    /// <summary>The table's name.</summary>
    public string? Name { get; set; }

    /// <summary>The table's column headers.</summary>
    public List<SizeTableColumnDef> Columns { get; set; } = new List<SizeTableColumnDef>();

    /// <summary>
    /// Cell text, row-major: <c>Rows[r][c]</c>. A null cell is one the capture could not read,
    /// distinct from an empty one.
    /// </summary>
    public List<List<string?>> Rows { get; set; } = new List<List<string?>>();
}

/// <summary>One size-table column header.</summary>
public class SizeTableColumnDef
{
    /// <summary>The column's name.</summary>
    public string? Name { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the spec describing the column's values.</summary>
    public string? SpecTypeId { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the unit quantifying the column's values.</summary>
    public string? UnitTypeId { get; set; }
}
