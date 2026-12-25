// Revit-FREE, like every file in this assembly (see FamilyModel.cs). Revit identities — UniqueId,
// BuiltInCategory, BuiltInParameter, StorageType — reach these types only as strings, put there by
// the project-capture adapter.
//
// Shape: docs/PROJECT-CAPTURE-PLAN.md, "Schema" and "Geometry → Encoding". Mutable classes with
// settable, pre-initialized collections, matching FamilyModel.cs; DocumentCaptureComparer supplies
// the value equality that choice gives up.
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// The project-capture envelope: one Revit document captured by the reflection engine, as a graph
/// of <see cref="Node"/>s keyed by <c>UniqueId</c> plus a deduplicated geometry table.
/// </summary>
/// <remarks>
/// <para>
/// <b>A new envelope, not an extension of <see cref="FamilyReference"/>.</b> The body is
/// schema-light by design — reflection decides what is in it — so what this type fixes is the
/// envelope and the value encoding (<see cref="ValueNode"/>), and that is what
/// <see cref="DocumentCaptureValidator"/> checks.
/// </para>
/// <para>
/// <b>Kind detection.</b> A capture writes <c>"kind": "project"</c> at the top level; a family
/// document has no <c>kind</c> at all, which is how <see cref="DocumentCaptureFile.DetectKind"/>
/// tells the two apart without disturbing any family file already written.
/// </para>
/// <para>
/// Every string member is nullable for the reason <see cref="FamilyReference"/> gives: the
/// deserializer does not honour non-nullable annotations, so presence is the validator's job.
/// </para>
/// </remarks>
public class DocumentCapture
{
    /// <summary>One of <see cref="DocumentKinds"/>. Writers stamp <see cref="DocumentKinds.Project"/>.</summary>
    public string? Kind { get; set; } = DocumentKinds.Project;

    /// <summary>Writers stamp <see cref="SchemaVersions.DocumentCaptureCurrent"/>.</summary>
    public int SchemaVersion { get; set; } = SchemaVersions.DocumentCaptureCurrent;

    /// <summary>The captured document — a path or title, as the adapter recorded it.</summary>
    public string? Source { get; set; }

    public string? RevitVersion { get; set; }

    /// <summary>Must be <see cref="DateTimeKind.Utc"/>; see <see cref="FamilyReference.CapturedUtc"/>.</summary>
    public DateTime? CapturedUtc { get; set; }

    /// <summary>Hash of the scope manifest that drove the capture, so two captures can be checked for like scope.</summary>
    public string? ScopeManifestHash { get; set; }

    /// <summary>
    /// The element graph, keyed by <c>UniqueId</c>. Keys match <b>ordinally</b> (a <c>ref</c> must
    /// spell its target exactly), and two keys differing only by case are a validation error
    /// because the planned split layout names one file per key and Windows filesystems fold case.
    /// </summary>
    public Dictionary<string, Node> Nodes { get; set; } = new Dictionary<string, Node>();

    /// <summary>
    /// Geometry, deduplicated, keyed by the lowercase hex sha256 a <c>geometry</c>
    /// <see cref="ValueNode"/> carries in <see cref="ValueNode.Ref"/>.
    /// </summary>
    public Dictionary<string, GeometryBlob> Geometry { get; set; } = new Dictionary<string, GeometryBlob>();

    /// <summary>
    /// The types and enum names this file uses, keyed by full type name; <see cref="TypeUses"/> says which.
    /// Null (absent from the JSON) when not recorded. A type the writer could not look up is left out.
    /// </summary>
    public Dictionary<string, TypeDef>? Types { get; set; }

    /// <summary>How much of the document this file holds. Null (absent from the JSON) when not recorded.</summary>
    public CaptureCoverage? Coverage { get; set; }

    /// <summary>What the capture was asked to read. Null (absent from the JSON) when not recorded.</summary>
    public CaptureScope? Scope { get; set; }

    public List<string> Warnings { get; set; } = new List<string>();
}

/// <summary>One captured element: its runtime type, category, name, reflected members and parameters.</summary>
public class Node
{
    /// <summary>Runtime type name, e.g. <c>Autodesk.Revit.DB.ViewSchedule</c>.</summary>
    public string? Class { get; set; }

    /// <summary>A <c>BuiltInCategory</c> member name (e.g. <c>OST_Walls</c>), or null when the element has none.</summary>
    public string? Category { get; set; }

    public string? Name { get; set; }

    /// <summary>
    /// <c>true</c> for a <b>stub</b>: an element or category the capture reached only by reference,
    /// outside its roots, so that every <c>ref</c> resolves. A stub carries <see cref="Class"/>,
    /// <see cref="Category"/> and <see cref="Name"/> only; its <see cref="Members"/> and
    /// <see cref="Parameters"/> are empty because it was not walked, not because it has none.
    /// Null (absent from the JSON) for a walked node. Writers never write <c>false</c>; the
    /// validator rejects it, so there is one encoding per meaning.
    /// </summary>
    public bool? Stub { get; set; }

    /// <summary>
    /// The number Revit shows as the element's id, only on a stub, to look it up in Revit by. It holds for this
    /// document at this time; the key of the node is what identifies the element. Null for a category, which is no
    /// element, for a walked node, and in captures made before this field.
    /// </summary>
    public long? ElementId { get; set; }

    public Dictionary<string, ValueNode> Members { get; set; } = new Dictionary<string, ValueNode>();

    /// <summary>
    /// In capture order. A list rather than a map because the identity is two-part
    /// (<see cref="ParameterEntry.Kind"/> + <see cref="ParameterEntry.Key"/>); the validator
    /// rejects a repeated pair.
    /// </summary>
    public List<ParameterEntry> Parameters { get; set; } = new List<ParameterEntry>();

    /// <summary>The node's shape and placement. Null (absent from the JSON) when no geometry was captured for it.</summary>
    public NodeGeometry? Geometry { get; set; }
}

/// <summary>
/// One parameter of a node, keyed by its definition's identity.
/// </summary>
/// <remarks>
/// <para>
/// <b>Identity is flat: <see cref="Kind"/> + <see cref="Key"/>.</b> <c>builtIn</c> → the
/// <c>BuiltInParameter</c> member name; <c>shared</c> → the shared-parameter GUID ("D" format,
/// lowercase); <c>project</c> → the project parameter's name. See <see cref="ParameterKinds"/>.
/// </para>
/// <para>
/// <b>The value is a <see cref="ValueNode"/>, not a <see cref="ParameterValue"/>.</b>
/// <c>ParameterValue</c> carries an ElementId as its integer text and its integer slot is 32-bit;
/// in a project capture an id-valued parameter must be a <c>ref</c> to a node's <c>UniqueId</c>
/// so the validator (and later the graph diff) can resolve it exactly like a reflected member,
/// and <c>ElementId.Value</c> is 64-bit from R24. One encoding for members and parameters means
/// one resolver.
/// </para>
/// </remarks>
public class ParameterEntry
{
    /// <summary>One of <see cref="ParameterKinds"/>.</summary>
    public string? Kind { get; set; }

    /// <summary>The definition identity within <see cref="Kind"/>.</summary>
    public string? Key { get; set; }

    /// <summary>Revit's <c>StorageType</c> member name: <c>Double</c>, <c>Integer</c>, <c>String</c>, <c>ElementId</c>, <c>None</c>.</summary>
    public string? StorageType { get; set; }

    /// <summary>
    /// The id of the spec that says which quantity a double is, and so which internal unit it has, such as
    /// <c>autodesk.spec.aec:length-2.0.0</c>. With its version, as Revit gives it (<see cref="TypeIds"/>). Null means
    /// "not recorded", never "no unit": older captures lack it, and for some parameters Revit names none.
    /// </summary>
    public string? Spec { get; set; }

    /// <summary>Doubles in internal units; an ElementId as a <c>ref</c>.</summary>
    public ValueNode? Value { get; set; }

    /// <summary>
    /// <c>AsValueString()</c>, optional: it depends on project units, so it is an extra for
    /// readers, never the value.
    /// </summary>
    public string? Display { get; set; }
}

/// <summary>
/// One deduplicated geometry entry (docs/GEOMETRY-PLAN.md). Its key in
/// <see cref="DocumentCapture.Geometry"/> is <see cref="GeometryHasher.Shape(GeometryBlob)"/>.
/// </summary>
public class GeometryBlob
{
    /// <summary>Layer 1: the canonical summary. Not hashed.</summary>
    public GeometrySummary? Summary { get; set; }

    /// <summary>Layer 2: the exact B-reps. A list, because one type often has several. Order carries no meaning.</summary>
    public List<BRepDef> Solids { get; set; } = new List<BRepDef>();

    /// <summary>
    /// Geometry that Revit itself holds only as a mesh. The stand-in for a B-rep that did not
    /// rebuild is <see cref="BRepDef.Fallback"/>, not this.
    /// </summary>
    public List<MeshDef> Meshes { get; set; } = new List<MeshDef>();

    /// <summary>Geometry that bounds nothing: free curves, points and polylines, whatever their type.</summary>
    public List<PrimitiveDef> Primitives { get; set; } = new List<PrimitiveDef>();

    /// <summary>Layer 3, optional: native ACIS interchange, present only if the step 0 spike allows.</summary>
    public SatBlob? Sat { get; set; }

    /// <summary>
    /// Whether this says what the shape measures but not what it is (<see cref="GeometryLevels.Summary"/>).
    /// Its key is the hash of the shape that was read, and cannot be computed from this.
    /// </summary>
    public bool IsSummaryOnly() =>
        Summary is not null && !(Solids?.Count > 0) && !(Meshes?.Count > 0) && !(Primitives?.Count > 0) && Sat is null;
}

/// <summary>
/// Layer 1 geometry summary for one <c>GeometryElement</c>. Doubles are in internal units and are
/// rounded by the adapter to a stated tolerance before they get here, so kernel noise does not
/// read as a change. A non-finite double is written as a string (<c>"NaN"</c>, <c>"Infinity"</c>,
/// <c>"-Infinity"</c>), as <see cref="ValueNode"/> writes one, rather than making the writer throw.
/// </summary>
public class GeometrySummary
{
    public int SolidCount { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double Volume { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double SurfaceArea { get; set; }

    /// <summary>Null when the geometry has no extent.</summary>
    public PointDef? BoundingBoxMin { get; set; }

    /// <summary>Null when the geometry has no extent.</summary>
    public PointDef? BoundingBoxMax { get; set; }

    /// <summary>Null when the geometry has no volume.</summary>
    public PointDef? Centroid { get; set; }

    public int FaceCount { get; set; }

    public int EdgeCount { get; set; }

    /// <summary>Face count per surface type name (<c>Plane</c>, <c>CylindricalSurface</c>, ...).</summary>
    public Dictionary<string, int> FaceSurfaceTypes { get; set; } = new Dictionary<string, int>();
}

/// <summary>
/// A point in internal units. The shape docs/PHASE-4-GEOMETRY.md specifies for every <c>XYZ</c>.
/// A non-finite coordinate is written as a string (<c>"NaN"</c>, <c>"Infinity"</c>,
/// <c>"-Infinity"</c>), as <see cref="ValueNode"/> writes one.
/// </summary>
public class PointDef
{
    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double X { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double Y { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double Z { get; set; }
}

/// <summary>A Layer 3 ACIS blob, normalised before hashing (its header carries a timestamp).</summary>
public class SatBlob
{
    /// <summary><c>acis-sat</c>.</summary>
    public string? Format { get; set; }

    /// <summary>Lowercase hex sha256 of the normalised SAT text.</summary>
    public string? Sha256 { get; set; }

    /// <summary>Base64 of the normalised SAT text.</summary>
    public string? Data { get; set; }
}

/// <summary>The <see cref="DocumentCapture.Kind"/> strings. Wire format: never rename one.</summary>
public static class DocumentKinds
{
    public const string Project = "project";
}

/// <summary>The <see cref="ParameterEntry.Kind"/> strings. Wire format: never rename one.</summary>
public static class ParameterKinds
{
    /// <summary>Key is a <c>BuiltInParameter</c> member name, e.g. <c>WALL_ATTR_WIDTH_PARAM</c>.</summary>
    public const string BuiltIn = "builtIn";

    /// <summary>Key is the shared parameter's GUID, "D" format, lowercase.</summary>
    public const string Shared = "shared";

    /// <summary>Key is the (non-shared) project parameter's name.</summary>
    public const string Project = "project";

    internal static bool IsKnown(string? kind) =>
        kind == BuiltIn || kind == Shared || kind == Project;
}

/// <summary>
/// How a <c>ref</c> <see cref="ValueNode"/> names something that is not a node in the capture.
/// </summary>
/// <remarks>
/// A built-in target is written <c>&lt;EnumType&gt;.&lt;Member&gt;</c> —
/// <c>BuiltInCategory.OST_Walls</c>, <c>BuiltInParameter.WALL_ATTR_WIDTH_PARAM</c> — and the
/// validator accepts a <c>ref</c> that starts with one of <see cref="Prefixes"/> followed by a
/// member that is an identifier (<c>[A-Za-z_][A-Za-z0-9_]*</c>), without checking the member
/// against any Revit version's enum
/// (this assembly is Revit-free). Every other <c>ref</c> must be a key of
/// <see cref="DocumentCapture.Nodes"/>. No <c>UniqueId</c> can collide with a prefix: Revit's are
/// lowercase hex and hyphens. A new built-in family of targets is added here, nowhere else.
/// </remarks>
public static class BuiltInRefs
{
    public const string CategoryPrefix = "BuiltInCategory.";

    public const string ParameterPrefix = "BuiltInParameter.";

    /// <summary>
    /// A built-in line pattern: a negative id with no element behind it (Revit 2024 reports
    /// <c>-3000010</c> for <c>LinePatternElement.GetSolidPatternId()</c>, and <c>-3000011</c> to
    /// <c>-3000020</c> for the rest). There is no Revit enum for these, so the member is
    /// <c>Solid</c> for the solid pattern and <c>Id</c> plus the negated id for the rest
    /// (<c>Id3000012</c>), not an enum member. The pattern's name is not used: it is the UI's,
    /// so it changes with the UI language.
    /// </summary>
    public const string LinePatternPrefix = "BuiltInLinePattern.";

    /// <summary>Every accepted built-in prefix.</summary>
    public static IReadOnlyList<string> Prefixes { get; } = new[] { CategoryPrefix, ParameterPrefix, LinePatternPrefix };

    public static string Category(string member) => CategoryPrefix + member;

    public static string Parameter(string member) => ParameterPrefix + member;

    public static string LinePattern(string member) => LinePatternPrefix + member;

    /// <summary>True when <paramref name="target"/> is a well-formed built-in reference.</summary>
    public static bool IsBuiltIn(string? target)
    {
        if (target is null) return false;

        foreach (var prefix in Prefixes)
        {
            if (target.StartsWith(prefix, StringComparison.Ordinal))
                return IsIdentifier(target, prefix.Length);
        }

        return false;
    }

    /// <summary><c>[A-Za-z_][A-Za-z0-9_]*</c> from <paramref name="start"/> to the end — the shape of every enum member name.</summary>
    private static bool IsIdentifier(string text, int start)
    {
        if (start >= text.Length) return false;

        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            var letter = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';
            if (!letter && (i == start || c < '0' || c > '9'))
                return false;
        }

        return true;
    }
}
