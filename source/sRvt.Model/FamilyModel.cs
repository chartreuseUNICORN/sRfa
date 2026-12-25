// Revit-FREE POCOs. No Autodesk.* reference may appear in this file — or anywhere in this
// assembly — ever. This is the rule FamilyDiff's DiffEngine\FamilyReference.cs carries in its own
// header, and it matters more here, not less: this assembly is packaged and loaded into add-ins
// that target five different Revit versions, so it cannot bind to any one of them. Revit type
// identities (ForgeTypeId, StorageType, ElementId, BuiltInParameter) are carried as strings.
//
// Shape: the union described in docs/PLAN.md, "Schema v1" — FamilyDiff's FamilyReference v4
// supplies coverage, FamilyForge's FamilyMetadata 0.1.0 supplies CategoryId, IsReporting, the
// typed nested-family and shared-parameter lists, and Warnings.
//
// Mutable classes with settable, pre-initialized collections, matching FamilyDiff's style. That
// choice costs value equality, which records would have given for free; FamilyReferenceComparer
// supplies it instead.
using System;
using System.Collections.Generic;

namespace sRvt;

/// <summary>
/// Serializable snapshot of a family document — the in-memory form of the canonical family JSON
/// (docs/VISION.md). Envelope metadata plus parameter definitions, per-type value snapshots,
/// element-level coverage, and dimension/alignment relations. Pure data: the Revit read that
/// populates it lives in each consumer's extractor, and will move here only at phase 5.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every string member is nullable, deliberately.</b> This type is a read model for files this
/// library did not write — famref v1–v4 and forge manifest 0.1.0, both of which carry explicit
/// <c>null</c> in slots a later schema made mandatory. <c>System.Text.Json</c> does not enforce
/// nullable reference annotations, so it will place <c>null</c> into a non-nullable slot without
/// complaint; declaring these non-nullable would be an annotation consumers compile against and
/// the runtime does not honour. Presence guarantees are a validator's job, not the model's.
/// </para>
/// <para>
/// Absence is meaningful and distinct from a default. <see cref="Category"/> is null on famref
/// v1/v2 because that schema had no such field, and FamilyDiff's diff engine reads null as
/// "unknown — never a change" rather than as "the category was cleared". <see cref="CategoryId"/>
/// and <see cref="ParameterDef.IsReporting"/> are nullable for the same reason: a famref capture
/// never recorded them, and null says so without claiming the id was 0 or the flag was false.
/// </para>
/// </remarks>
public class FamilyReference
{
    /// <summary>
    /// The schema this snapshot conforms to. Writers stamp <see cref="SchemaVersions.Current"/>
    /// and nothing else; the legacy readers promote what they load to it.
    /// </summary>
    public int SchemaVersion { get; set; } = SchemaVersions.Current;

    public string? FamilyName { get; set; }

    /// <summary>Path of the <c>.rfa</c> this was captured from, as the capturing machine saw it.</summary>
    public string? SourcePath { get; set; }

    /// <summary>Revit release the capture ran under, e.g. "2024".</summary>
    public string? RevitVersion { get; set; }

    /// <summary>
    /// The family document's category. Two encodings exist in the wild — FamilyDiff writes the
    /// display name ("Mechanical Equipment"), FamilyForge writes the enum name
    /// ("OST_MechanicalEquipment") — which is why <see cref="CategoryId"/> travels alongside it as
    /// the stable identity. Null means the source did not record a category, not that it had none.
    /// </summary>
    public string? Category { get; set; }

    /// <summary>
    /// The category's built-in integer id — the one category encoding that does not vary between
    /// the two capture tools or with the host's UI language. From FamilyForge 0.1.0; null on
    /// anything read from a famref, which never carried it.
    /// </summary>
    public int? CategoryId { get; set; }

    /// <summary>
    /// When the capture ran. <b>Must be <see cref="DateTimeKind.Utc"/>.</b> A local-kind value
    /// serializes with a UTC offset instead of "Z", so the same family captured on two machines
    /// in different time zones would produce different bytes — which is the exact failure the
    /// canonical format exists to prevent.
    /// </summary>
    /// <remarks>
    /// Nullable because the FamilyForge 0.1.0 manifest never recorded a capture time, and a model
    /// promoted from one has no honest value to put here. The alternative — leaving
    /// <c>default(DateTime)</c> — would stamp every such file with 0001-01-01 and let a sentinel
    /// masquerade as data all the way into a diff.
    /// </remarks>
    public DateTime? CapturedUtc { get; set; }

    public List<ParameterDef> Parameters { get; set; } = new List<ParameterDef>();

    public List<FamilyTypeSnapshot> Types { get; set; } = new List<FamilyTypeSnapshot>();

    /// <summary>
    /// Element-level snapshots: materials, images, nested family instances, connectors, reference
    /// planes, geometry forms. Empty on famref v1, which predates element coverage.
    /// </summary>
    public List<ElementSnapshot> Elements { get; set; } = new List<ElementSnapshot>();

    /// <summary>Dimension and alignment relations. Empty on famref v1–v3.</summary>
    public List<DimensionSnapshot> Dimensions { get; set; } = new List<DimensionSnapshot>();

    /// <summary>
    /// Typed nested-family summary from FamilyForge 0.1.0. This overlaps <see cref="Elements"/>
    /// entries whose <see cref="ElementSnapshot.Category"/> is "Nested Family": the two capture
    /// tools recorded the same subject at different depths, and schema v1 keeps both rather than
    /// discarding either tool's data. A model read from a famref populates only the element form;
    /// one read from a forge manifest populates only this one.
    /// </summary>
    public List<NestedFamilyRef> NestedFamilies { get; set; } = new List<NestedFamilyRef>();

    /// <summary>Typed shared-parameter bindings from FamilyForge 0.1.0.</summary>
    public List<SharedParameterRef> SharedParameters { get; set; } = new List<SharedParameterRef>();

    /// <summary>
    /// Family size lookup tables, captured as values rather than as a file reference.
    /// </summary>
    /// <remarks>
    /// A rebuild that restores the <c>size_lookup(...)</c> formula text but not the table it reads
    /// produces a family that loads, flexes, and passes every parameter comparison while being
    /// silently the wrong size. The formula round-trips perfectly; the data it reads does not. That
    /// is why the cells travel here in full.
    /// </remarks>
    public List<SizeTableSnapshot> SizeTables { get; set; } = new List<SizeTableSnapshot>();

    /// <summary>
    /// Geometry, deduplicated, keyed by <see cref="GeometryHasher.Shape"/>: what
    /// <see cref="ElementSnapshot.Geometry"/> places. The same table as <see cref="DocumentCapture.Geometry"/>.
    /// </summary>
    /// <remarks>
    /// Null, and absent from the JSON, when the capture did not read geometry, as no capture did before
    /// this member existed. An empty table says that it was read and no element has any.
    /// </remarks>
    public Dictionary<string, GeometryBlob>? Geometry { get; set; }

    /// <summary>
    /// What the capture was asked to read, when that was less than everything: see <see cref="CaptureScope"/>. Of its
    /// members a family has <see cref="CaptureScope.AllElements"/>, <see cref="CaptureScope.Geometry"/>,
    /// <see cref="CaptureScope.RebuildTested"/>, and the classes and UniqueIds of <see cref="CaptureScope.Selection"/>.
    /// </summary>
    /// <remarks>
    /// Null, and absent from the JSON, when every element was read with full geometry and every shape was tested by
    /// rebuilding it, and in every file made before this member existed. What is missing from a capture with a scope may be
    /// in the family all the same.
    /// </remarks>
    public CaptureScope? Scope { get; set; }

    /// <summary>
    /// Capture-time problems that were not severe enough to abandon the capture. FamilyForge
    /// collects these rather than throwing; recording them keeps a partial capture honest about
    /// being partial instead of silently under-reporting.
    /// </summary>
    public List<string> Warnings { get; set; } = new List<string>();
}

/// <summary>
/// Definition and identity of one family parameter, independent of any type's value. The identity
/// markers (<see cref="IsShared"/>, <see cref="SharedGuid"/>, <see cref="BuiltInId"/>)
/// distinguish a parameter beyond its name, so that renaming one reads as remove + add rather
/// than as a silent modification.
/// </summary>
public class ParameterDef
{
    public string? Name { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the parameter's data type. Null if unknown.</summary>
    public string? DataTypeId { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the parameter's group. Null if unknown.</summary>
    public string? GroupTypeId { get; set; }

    public bool IsInstance { get; set; }

    /// <summary>Formula string, or null when the parameter has no formula.</summary>
    public string? Formula { get; set; }

    /// <summary>Revit's StorageType enum name: "Double", "Integer", "String", "ElementId".</summary>
    public string? StorageType { get; set; }

    public bool IsShared { get; set; }

    /// <summary>Shared-parameter GUID in string form, or null when the parameter is not shared.</summary>
    public string? SharedGuid { get; set; }

    /// <summary>
    /// Built-in parameter identity (the <c>BuiltInParameter</c> enum name), or null when the
    /// parameter has family or shared origin.
    /// </summary>
    public string? BuiltInId { get; set; }

    /// <summary>
    /// Whether the parameter reports a dimension value rather than driving one. From FamilyForge
    /// 0.1.0; null on anything read from a famref, which never captured it — null means "not
    /// recorded", not "false".
    /// </summary>
    public bool? IsReporting { get; set; }

    /// <summary>
    /// Zero-based position of this parameter in the family's own parameter order — the sequence
    /// Revit shows in the Family Types dialog and that <c>FamilyManager.ReorderParameters</c> sets.
    /// Null means not recorded, which is every famref and forge manifest: neither format captured it.
    /// </summary>
    /// <remarks>
    /// This travels <i>alongside</i> the name sort rather than replacing it. The capture emits
    /// parameters in name order for determinism — Revit's own enumeration order is not stable across
    /// sessions — so the authored ordinal would otherwise be destroyed by the very sort that makes
    /// the bytes reproducible. Determinism comes from the sort; parity comes from this field.
    /// </remarks>
    public int? Order { get; set; }
}

/// <summary>One family type: its name, and the value of every parameter keyed by parameter name.</summary>
public class FamilyTypeSnapshot
{
    public string? Name { get; set; }

    public Dictionary<string, ParameterValue> Values { get; set; }
        = new Dictionary<string, ParameterValue>();
}

/// <summary>
/// A parameter's value for one type. The typed slots mirror Revit's StorageType and only the
/// matching one is populated; the rest stay null and are omitted from the JSON.
/// <see cref="Display"/> is the invariant human-readable form. ElementId values are carried as
/// their integer id in string form, so the model stays Revit-free.
/// </summary>
public class ParameterValue
{
    public double? AsDouble { get; set; }
    public int? AsInteger { get; set; }
    public string? AsString { get; set; }
    public string? AsElementId { get; set; }
    public string? Display { get; set; }
}

/// <summary>
/// Snapshot of one element in the family document that is not itself a parameter: materials,
/// image types, nested family instances (document level only — evaluated by their parameter
/// values, with no recursion), connectors, reference planes and geometry forms.
/// </summary>
/// <remarks>
/// <para>
/// The shape is deliberately uniform: everything diffable is a named
/// <see cref="ParameterValue"/>. Element properties that are not literal Revit parameters —
/// <c>Material.Color</c>, a form's solid/void flag, a form's visibility summary — are stored as
/// pseudo-values under a stable display name rather than earning their own typed member. That is
/// why schema v1 has no separate visibility type: visibility arrives as
/// <c>Values["Visibility"]</c>, a preformatted invariant string.
/// </para>
/// <para>
/// Connectors keep this shape rather than FamilyForge's flat <c>ConnectorSpec</c>, because
/// <see cref="Associations"/> is what RfaTest's connector-parameter-association requirement
/// depends on and the flat form cannot express it (docs/PLAN.md). FamilyForge's typed connector
/// fields — domain, direction, system classification, shape — fold into
/// <see cref="Values"/> as additional entries.
/// </para>
/// </remarks>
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

    /// <summary>
    /// The UniqueIds of the elements that this one combines, in ordinal order: the forms, solid and
    /// void, of a geometry combination. Null (absent from the JSON) on any other element, and in a
    /// capture that did not record them.
    /// </summary>
    /// <remarks>
    /// A member with no <see cref="Geometry"/> is drawn by the element that lists it here: Revit gives
    /// the joined or cut shape to the combination and none to its members.
    /// </remarks>
    public List<string>? Members { get; set; }

    /// <summary>
    /// The element's shapes and where they are, as on <see cref="Node.Geometry"/>, in the family's
    /// coordinates. Null (absent from the JSON) when it has none, or when the capture did not read
    /// geometry: see <see cref="FamilyReference.Geometry"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="PlacedShape.FaceMaterials"/> name materials by UniqueId. A family capture does not
    /// have its materials among its elements, so nothing in the file resolves those names.
    /// </remarks>
    public NodeGeometry? Geometry { get; set; }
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

    public bool IsLocked { get; set; }

    /// <summary>Equality (EQ) constraint state; null when the dimension does not support one.</summary>
    public bool? AreSegmentsEqual { get; set; }

    public int SegmentCount { get; set; }

    /// <summary>Internal-unit value, single-segment dimensions only; null otherwise.</summary>
    public double? Value { get; set; }

    /// <summary>Units-aware display string for <see cref="Value"/>, or null.</summary>
    public string? ValueString { get; set; }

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

    public string? ElementUniqueId { get; set; }

    /// <summary>
    /// The endpoint element's <c>ElementId</c> in string form, or null when not recorded. Same
    /// volatility and same purpose as <see cref="ElementSnapshot.ElementId"/>: it is what lets an
    /// endpoint be resolved back to the captured element it lands on.
    /// </summary>
    public string? ElementId { get; set; }

    public string? ElementName { get; set; }
    public string? ElementCategory { get; set; }

    /// <summary><c>ElementReferenceType</c> enum name, or null.</summary>
    public string? ReferenceType { get; set; }

    /// <summary>
    /// What this endpoint lands on, and therefore whether a rebuild can re-attach it:
    /// <c>"ReferencePlane"</c>, <c>"NamedElement"</c>, <c>"Geometry"</c> or
    /// <c>"Unresolved"</c>. Null means the capture did not classify it — every famref, which
    /// recorded endpoints without ever asking this question.
    /// </summary>
    /// <remarks>
    /// The distinction is the difference between a reconstructible dimension and a decorative one.
    /// A dimension anchored to a named reference plane can be recreated, because the plane is
    /// re-derivable by name in the rebuilt document. One anchored to a face of a solid cannot: the
    /// stable reference string names geometry that will not exist until the solid is rebuilt, and
    /// will not carry the same identity when it is. Recording the classification at capture time
    /// keeps it a measurement; inferring it later from the reference string would be a guess.
    /// </remarks>
    public string? Anchor { get; set; }
}

/// <summary>
/// A nested family reference, as FamilyForge 0.1.0 recorded it: name and category only. See
/// <see cref="FamilyReference.NestedFamilies"/> for how this relates to the richer
/// <see cref="ElementSnapshot"/> form FamilyDiff captures for the same subject.
/// </summary>
public class NestedFamilyRef
{
    public string? Name { get; set; }
    public string? Category { get; set; }
}

/// <summary>A shared-parameter binding, as FamilyForge 0.1.0 recorded it.</summary>
public class SharedParameterRef
{
    public string? Name { get; set; }

    /// <summary>The shared parameter's GUID in string form.</summary>
    public string? Guid { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the parameter's data type.</summary>
    public string? DataType { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the parameter's group.</summary>
    public string? ParameterGroup { get; set; }
}

/// <summary>
/// One family size lookup table: its typed column headers and its cells, row-major.
/// </summary>
/// <remarks>
/// This earns a type rather than folding into <see cref="ElementSnapshot"/>'s pseudo-values, which
/// is where every other non-parameter property in this schema goes. A table is genuinely tabular:
/// expressing it as a flat name-keyed dictionary would mean inventing a cell-coordinate key syntax
/// and would leave each column's spec and unit with nowhere to live. Precedent is
/// <see cref="DimensionSnapshot"/>, which earned a type for the same reason.
/// </remarks>
public class SizeTableSnapshot
{
    public string? Name { get; set; }

    public List<SizeTableColumnDef> Columns { get; set; } = new List<SizeTableColumnDef>();

    /// <summary>
    /// Cell text, row-major: <c>Rows[r][c]</c>. Row and column order are meaningful and preserved —
    /// a size lookup matches on the ordered column sequence, so reordering either would change what
    /// the table means. A null cell is one the capture could not read, distinct from an empty one.
    /// </summary>
    public List<List<string?>> Rows { get; set; } = new List<List<string?>>();
}

/// <summary>
/// One size-table column header. The spec and unit are what make a re-imported table <i>mean</i>
/// the same thing rather than merely look the same.
/// </summary>
public class SizeTableColumnDef
{
    public string? Name { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the spec describing the column's values.</summary>
    public string? SpecTypeId { get; set; }

    /// <summary><c>ForgeTypeId.TypeId</c> of the unit quantifying the column's values.</summary>
    public string? UnitTypeId { get; set; }
}
