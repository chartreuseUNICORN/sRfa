// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
//
// Shape: docs/GEOMETRY-PLAN.md, "Data model". Derived backwards from what Revit's creation calls
// take. Topology is typed, because it is the same for every solid; curves and surfaces are not
// (PrimitiveDef). Lengths are in internal units (feet), angles in radians.
using System.Collections.Generic;
using System.Text.Json.Serialization;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// One curve, surface, point or polyline of any type: its runtime type name and its readable
/// members, as the reflection walker records them.
/// </summary>
/// <remarks>
/// There is no list of known types. A type is recreated by finding a public factory or constructor
/// whose arguments the members supply (<c>sRvt.Reflection.Binding</c>), so one that nobody has
/// thought of yet is recorded, ordered, hashed and compared the same way as a line.
/// </remarks>
public class PrimitiveDef
{
    /// <summary>The full runtime type name.</summary>
    public string? Type { get; set; }

    /// <summary>
    /// Member name to value. Holds only members that were read: one that policy denies, or that
    /// threw, is left out.
    /// </summary>
    public Dictionary<string, ValueNode> Members { get; set; } = new Dictionary<string, ValueNode>();
}

/// <summary>One edge of a <see cref="BRepDef"/>. Its direction is the curve's, as Revit gives it.</summary>
public class EdgeDef
{
    /// <summary>Unique within the B-rep. In canonical order, the edge's index.</summary>
    public int Id { get; set; }

    public PrimitiveDef? Curve { get; set; }
}

/// <summary>One use of an edge by a loop.</summary>
public class CoEdgeDef
{
    /// <summary>An <see cref="EdgeDef.Id"/> of the same B-rep.</summary>
    public int EdgeId { get; set; }

    /// <summary>True when the loop runs against the edge's curve (<c>AddCoEdge</c>'s <c>bCoEdgeIsReversed</c>).</summary>
    public bool Reversed { get; set; }
}

/// <summary>One closed boundary of a face. The order is cyclic: where it starts carries no meaning.</summary>
public class LoopDef
{
    public List<CoEdgeDef> CoEdges { get; set; } = new List<CoEdgeDef>();
}

/// <summary>
/// One face of a <see cref="BRepDef"/>. It has no material: elements with one shape share it, and
/// their materials are in <see cref="PlacedShape.FaceMaterials"/>.
/// </summary>
public class FaceDef
{
    /// <summary>Null when it could not be read; the face then carries <see cref="Mesh"/>.</summary>
    public PrimitiveDef? Surface { get; set; }

    /// <summary>False when the face's normal opposes its surface's. <c>AddFace</c> takes the negation (<c>bFaceIsReversed</c>).</summary>
    public bool OrientationMatchesSurface { get; set; }

    public List<LoopDef> Loops { get; set; } = new List<LoopDef>();

    /// <summary>The face's triangles. Set when, and only when, there is no <see cref="Surface"/>.</summary>
    public MeshDef? Mesh { get; set; }
}

/// <summary>An exact boundary representation, in the shape <c>BRepBuilder</c> takes.</summary>
public class BRepDef
{
    /// <summary>One of <see cref="BRepKinds"/>.</summary>
    public string? Kind { get; set; }

    /// <summary>
    /// True for a solid turned inside out, as Revit gives a void form: its volume is negative, and
    /// <c>BRepBuilder</c> takes it only as a void. Null (absent from the JSON) for any other. Not
    /// hashed, because the faces and edges already run the other way.
    /// </summary>
    public bool? IsVoid { get; set; }

    public List<EdgeDef> Edges { get; set; } = new List<EdgeDef>();

    public List<FaceDef> Faces { get; set; } = new List<FaceDef>();

    /// <summary>
    /// The order to add <see cref="Faces"/> to <c>BRepBuilder</c> in, as their indices. Null for the
    /// stored order. The shape is the same in any order, but Revit approximates the area of a face
    /// with curved edges, and the result depends on the order (by up to 1e-3 relative). So this is
    /// present only where the stored order does not build, or does not give the original's volume and
    /// area, and the original's own order was used instead. Not hashed.
    /// </summary>
    public List<int>? BuildOrder { get; set; }

    /// <summary>
    /// The whole shape's triangles. Present only when, at capture time, the B-rep did not build or
    /// was not where the original is; whoever rebuilds it then uses these and not the B-rep. Without
    /// them the B-rep is used, also when Revit gives it another volume or area than the original.
    /// Not hashed: triangulation is not a stable identity.
    /// </summary>
    public MeshDef? Fallback { get; set; }
}

/// <summary>A triangle mesh.</summary>
public class MeshDef
{
    public List<PointDef> Vertices { get; set; } = new List<PointDef>();

    /// <summary>Indices into <see cref="Vertices"/>, three per triangle.</summary>
    public List<int> Triangles { get; set; } = new List<int>();
}

/// <summary>A placement, with the members of Revit's <c>Transform</c>.</summary>
public class TransformDef
{
    public PointDef? Origin { get; set; }

    public PointDef? BasisX { get; set; }

    public PointDef? BasisY { get; set; }

    public PointDef? BasisZ { get; set; }

    /// <summary>Null when Revit defines none: <c>Transform.Scale</c> throws for a non-conformal transform.</summary>
    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double? Scale { get; set; }
}

/// <summary>An axis-aligned box.</summary>
public class BoxDef
{
    public PointDef? Min { get; set; }

    public PointDef? Max { get; set; }
}

/// <summary>
/// What shapes a node has and where they are. Compare two of them with <see cref="GeometryChanges"/>.
/// </summary>
/// <remarks>
/// A list, because one element can hold several instances of other geometry beside its own. Each
/// instance is one entry with the instance's transform; geometry under no instance is one entry,
/// stored relative to its bounding-box minimum.
/// </remarks>
public class NodeGeometry
{
    /// <summary>In the order <see cref="GeometryHasher.Order"/> gives, which carries no meaning.</summary>
    public List<PlacedShape> Shapes { get; set; } = new List<PlacedShape>();

    /// <summary>Bounding box of all of it, in model coordinates.</summary>
    public BoxDef? Box { get; set; }
}

/// <summary>One shape and where it is.</summary>
public class PlacedShape
{
    /// <summary>A <see cref="DocumentCapture.Geometry"/> or <see cref="FamilyReference.Geometry"/> key.</summary>
    public string? Shape { get; set; }

    /// <summary>From the shape's coordinates to the model's.</summary>
    public TransformDef? Placement { get; set; }

    /// <summary><see cref="GeometryHasher.Placement"/> of <see cref="Placement"/>.</summary>
    public string? PlacementHash { get; set; }

    /// <summary>
    /// The materials of the shape's faces, as refs (a node key or a <see cref="BuiltInRefs"/> name).
    /// An entry is null for a face with none. One entry stands for every face when they all agree;
    /// otherwise there is one per face of <see cref="GeometryBlob.Solids"/>, solid by solid in the
    /// blob's order, then one per mesh of <see cref="GeometryBlob.Meshes"/>. Null when no face has a
    /// material. Empty when the faces differ and the blob is only a summary, so that they cannot be listed.
    /// </summary>
    /// <remarks>
    /// Here and not on the face, because the blob table is keyed by the shape's hash: elements with
    /// one shape and different materials share a blob. A family capture has no nodes, so there a ref is
    /// a UniqueId that the file does not resolve.
    /// </remarks>
    public List<string?>? FaceMaterials { get; set; }
}

/// <summary>The <see cref="BRepDef.Kind"/> strings. Wire format: never rename one.</summary>
public static class BRepKinds
{
    public const string Solid = "Solid";
    public const string OpenShell = "OpenShell";

    internal static bool IsKnown(string? kind) => kind is Solid or OpenShell;
}
