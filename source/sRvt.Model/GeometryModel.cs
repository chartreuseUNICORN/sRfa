// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
//
// Shape: docs/GEOMETRY-PLAN.md, "Data model". Derived backwards from what Revit's creation calls
// take, so every type's documentation names the argument each slot feeds. Lengths are in internal
// units (feet), angles in radians.
using System.Collections.Generic;
using System.Text.Json.Serialization;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// One curve: a <see cref="Kind"/> and the numbers needed to recreate it. Flat with nullable
/// per-kind slots, for the reason <see cref="ValueNode"/> gives; only the slots of the kind are set.
/// </summary>
/// <remarks>
/// Slots per kind (see <see cref="CurveKinds"/>), and the argument each one feeds:
/// <list type="bullet">
/// <item><c>Line</c>: <see cref="Points"/> = the two end points. <c>Line.CreateBound</c>.</item>
/// <item><c>Arc</c>: <see cref="Origin"/> centre, <see cref="Radius"/>, <see cref="StartParameter"/>
/// and <see cref="EndParameter"/> angles, <see cref="BasisX"/>, <see cref="BasisY"/>.
/// <c>Arc.Create(center, radius, startAngle, endAngle, xAxis, yAxis)</c>.</item>
/// <item><c>Ellipse</c>: as <c>Arc</c>, with <see cref="Radius"/> the x radius and
/// <see cref="RadiusY"/> the y radius. <c>Ellipse.CreateCurve</c>.</item>
/// <item><c>NurbSpline</c>: <see cref="Degree"/>, <see cref="Knots"/>, <see cref="Points"/> control
/// points, <see cref="Weights"/> (null when not rational). <c>NurbSpline.CreateCurve</c>.</item>
/// <item><c>HermiteSpline</c>: <see cref="Points"/>, <see cref="Periodic"/>, <see cref="Tangents"/>
/// (one per point), <see cref="Parameters"/> (one per point). <c>HermiteSpline.Create</c> takes only
/// the points, the periodic flag and the <i>normalised</i> first and last tangent; the rest is kept
/// because it fixes the curve exactly, whatever Revit's interpolation does.</item>
/// <item><c>CylindricalHelix</c>: <see cref="Origin"/> base point, <see cref="Radius"/>,
/// <see cref="BasisX"/>, <see cref="BasisZ"/> axis, <see cref="Pitch"/>,
/// <see cref="StartParameter"/>, <see cref="EndParameter"/>. <c>CylindricalHelix.Create</c>.</item>
/// <item><c>Unsupported</c>: <see cref="Points"/> = the tessellation. Not recreatable.</item>
/// </list>
/// A spline that covers only part of its knot range also sets <see cref="StartParameter"/> and
/// <see cref="EndParameter"/>, for <c>Curve.MakeBound</c>.
/// </remarks>
public class CurveDef
{
    /// <summary>One of <see cref="CurveKinds"/>.</summary>
    public string? Kind { get; set; }

    /// <summary>End points, control points, interpolation points or tessellation, by kind.</summary>
    public List<PointDef>? Points { get; set; }

    /// <summary>Centre of an arc or ellipse; base point of a helix.</summary>
    public PointDef? Origin { get; set; }

    public PointDef? BasisX { get; set; }

    public PointDef? BasisY { get; set; }

    /// <summary>Axis of a helix.</summary>
    public PointDef? BasisZ { get; set; }

    /// <summary>Radius; for an ellipse, the radius along <see cref="BasisX"/>.</summary>
    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double? Radius { get; set; }

    /// <summary>For an ellipse, the radius along <see cref="BasisY"/>.</summary>
    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double? RadiusY { get; set; }

    /// <summary>Raw start parameter; an angle for arcs, ellipses and helices.</summary>
    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double? StartParameter { get; set; }

    /// <summary>Raw end parameter; an angle for arcs, ellipses and helices.</summary>
    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double? EndParameter { get; set; }

    /// <summary>Helix pitch, signed as the creation call takes it: positive is right-handed, negative left-handed.</summary>
    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double? Pitch { get; set; }

    public int? Degree { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleListConverter))]
    public List<double>? Knots { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleListConverter))]
    public List<double>? Weights { get; set; }

    /// <summary>Hermite tangents as read, not normalised.</summary>
    public List<PointDef>? Tangents { get; set; }

    /// <summary>Hermite parameters.</summary>
    [JsonConverter(typeof(NonFiniteAsStringDoubleListConverter))]
    public List<double>? Parameters { get; set; }

    public bool? Periodic { get; set; }
}

/// <summary>One surface: a <see cref="Kind"/> and the numbers needed to recreate it. Flat, like <see cref="CurveDef"/>.</summary>
/// <remarks>
/// Slots per kind (see <see cref="SurfaceKinds"/>), and the argument each one feeds. "Frame" is
/// <see cref="Origin"/>, <see cref="BasisX"/>, <see cref="BasisY"/> and <see cref="BasisZ"/>, the
/// four arguments of <c>new Frame(...)</c>; all three axes are kept because a frame may be
/// left-handed.
/// <list type="bullet">
/// <item><c>Plane</c>: frame. <c>Plane.Create(Frame)</c>.</item>
/// <item><c>Cylindrical</c>: frame, <see cref="Radius"/>. <c>CylindricalSurface.Create</c>.</item>
/// <item><c>Conical</c>: frame (origin is the apex), <see cref="HalfAngle"/>. <c>ConicalSurface.Create</c>.</item>
/// <item><c>Revolved</c>: frame (Z is the axis), <see cref="Profile"/> in the same coordinates as
/// the frame's origin, not frame-local. <c>RevolvedSurface.Create(Frame, Curve)</c>.</item>
/// <item><c>Ruled</c>: for each side a rail curve (<see cref="Rail1"/>, <see cref="Rail2"/>) or, where
/// the side is a point, <see cref="RailPoint1"/> or <see cref="RailPoint2"/>. <c>RuledSurface.Create</c>.</item>
/// <item><c>Hermite</c>: <see cref="CountU"/>, <see cref="CountV"/>, <see cref="Points"/> (the net, in
/// the order Revit gives it), <see cref="PeriodicU"/>, <see cref="PeriodicV"/>. <c>HermiteSurface.Create</c>.
/// <see cref="ParametersU"/>, <see cref="ParametersV"/>, <see cref="TangentsU"/>,
/// <see cref="TangentsV"/> and <see cref="MixedDerivatives"/> are not arguments, but they fix the
/// surface exactly.</item>
/// <item><c>Nurbs</c>: <see cref="DegreeU"/>, <see cref="DegreeV"/>, <see cref="KnotsU"/>,
/// <see cref="KnotsV"/>, <see cref="ControlPoints"/> (V index runs fastest), <see cref="Weights"/>
/// (null when not rational), <see cref="ReverseOrientation"/>.
/// <c>BRepBuilderSurfaceGeometry.CreateNURBSSurface</c>.</item>
/// <item><c>Unsupported</c>: none; the face carries <see cref="FaceDef.Mesh"/>.</item>
/// </list>
/// <c>Ruled</c> and <c>Hermite</c> may also carry the <c>Nurbs</c> slots, as a second way to rebuild
/// a surface <c>BRepBuilder</c> does not accept directly. <see cref="Envelope"/> is optional for every kind.
/// </remarks>
public class SurfaceDef
{
    /// <summary>One of <see cref="SurfaceKinds"/>.</summary>
    public string? Kind { get; set; }

    public PointDef? Origin { get; set; }

    public PointDef? BasisX { get; set; }

    public PointDef? BasisY { get; set; }

    /// <summary>Plane normal, or the axis.</summary>
    public PointDef? BasisZ { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double? Radius { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double? HalfAngle { get; set; }

    public CurveDef? Profile { get; set; }

    public CurveDef? Rail1 { get; set; }

    public CurveDef? Rail2 { get; set; }

    public PointDef? RailPoint1 { get; set; }

    public PointDef? RailPoint2 { get; set; }

    public int? CountU { get; set; }

    public int? CountV { get; set; }

    /// <summary>The Hermite net. The NURBS control net is <see cref="ControlPoints"/>.</summary>
    public List<PointDef>? Points { get; set; }

    public bool? PeriodicU { get; set; }

    public bool? PeriodicV { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleListConverter))]
    public List<double>? ParametersU { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleListConverter))]
    public List<double>? ParametersV { get; set; }

    public List<PointDef>? TangentsU { get; set; }

    public List<PointDef>? TangentsV { get; set; }

    public List<PointDef>? MixedDerivatives { get; set; }

    public int? DegreeU { get; set; }

    public int? DegreeV { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleListConverter))]
    public List<double>? KnotsU { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleListConverter))]
    public List<double>? KnotsV { get; set; }

    /// <summary>The NURBS control net, <c>index = indexU * countV + indexV</c>.</summary>
    public List<PointDef>? ControlPoints { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleListConverter))]
    public List<double>? Weights { get; set; }

    /// <summary>The NURBS creation call's <c>bReverseOrientation</c>.</summary>
    public bool? ReverseOrientation { get; set; }

    /// <summary>The <c>BoundingBoxUV</c> <c>BRepBuilderSurfaceGeometry</c> optionally takes. Null passes none.</summary>
    public UvBoundsDef? Envelope { get; set; }
}

/// <summary>A rectangle in a surface's parameter space.</summary>
public class UvBoundsDef
{
    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double MinU { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double MinV { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double MaxU { get; set; }

    [JsonConverter(typeof(NonFiniteAsStringDoubleConverter))]
    public double MaxV { get; set; }
}

/// <summary>One edge of a <see cref="BRepDef"/>. Its direction is the curve's, as Revit gives it.</summary>
public class EdgeDef
{
    /// <summary>Unique within the B-rep. In canonical order, the edge's index.</summary>
    public int Id { get; set; }

    public CurveDef? Curve { get; set; }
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

/// <summary>One face of a <see cref="BRepDef"/>.</summary>
public class FaceDef
{
    public SurfaceDef? Surface { get; set; }

    /// <summary>False when the face's normal opposes its surface's. <c>AddFace</c> takes the negation (<c>bFaceIsReversed</c>).</summary>
    public bool OrientationMatchesSurface { get; set; }

    public List<LoopDef> Loops { get; set; } = new List<LoopDef>();

    /// <summary>
    /// The face's material, as a ref (a node key or a <see cref="BuiltInRefs"/> name), or null.
    /// </summary>
    /// <remarks>
    /// Not part of the shape hash, so repainting is not a shape change. Because the blob table is
    /// keyed by that hash, two elements with one shape and different materials share a blob, and a
    /// blob can hold only one of them. A writer must not put an instance's own material here.
    /// </remarks>
    public string? Material { get; set; }

    /// <summary>The face's triangles. Set when, and only when, the surface is <see cref="SurfaceKinds.Unsupported"/>.</summary>
    public MeshDef? Mesh { get; set; }
}

/// <summary>An exact boundary representation, in the shape <c>BRepBuilder</c> takes.</summary>
public class BRepDef
{
    /// <summary>One of <see cref="BRepKinds"/>.</summary>
    public string? Kind { get; set; }

    public List<EdgeDef> Edges { get; set; } = new List<EdgeDef>();

    public List<FaceDef> Faces { get; set; } = new List<FaceDef>();

    /// <summary>
    /// The whole shape's triangles, present only when the B-rep did not rebuild at capture time.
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
/// What shape a node has and where it is. Compare two of them with <see cref="GeometryChanges.Classify"/>.
/// </summary>
public class NodeGeometry
{
    /// <summary>A <see cref="DocumentCapture.Geometry"/> key. Null when the node is placed but no shape was captured.</summary>
    public string? Shape { get; set; }

    /// <summary>From the shape's coordinates to the model's.</summary>
    public TransformDef? Placement { get; set; }

    /// <summary><see cref="GeometryHasher.Placement"/> of <see cref="Placement"/>; set exactly when it is.</summary>
    public string? PlacementHash { get; set; }

    /// <summary>
    /// <c>true</c> when joins or cuts changed this instance's solids. Null (absent from the JSON)
    /// otherwise; like <see cref="Node.Stub"/>, writers never write <c>false</c>.
    /// </summary>
    public bool? Modified { get; set; }

    /// <summary>Bounding box in model coordinates.</summary>
    public BoxDef? Box { get; set; }
}

/// <summary>The <see cref="CurveDef.Kind"/> strings. Wire format: never rename one.</summary>
public static class CurveKinds
{
    public const string Line = "Line";
    public const string Arc = "Arc";
    public const string Ellipse = "Ellipse";
    public const string NurbSpline = "NurbSpline";
    public const string HermiteSpline = "HermiteSpline";
    public const string CylindricalHelix = "CylindricalHelix";
    public const string Unsupported = "Unsupported";

    internal static bool IsKnown(string? kind) =>
        kind is Line or Arc or Ellipse or NurbSpline or HermiteSpline or CylindricalHelix or Unsupported;
}

/// <summary>The <see cref="SurfaceDef.Kind"/> strings. Wire format: never rename one.</summary>
public static class SurfaceKinds
{
    public const string Plane = "Plane";
    public const string Cylindrical = "Cylindrical";
    public const string Conical = "Conical";
    public const string Revolved = "Revolved";
    public const string Ruled = "Ruled";
    public const string Hermite = "Hermite";
    public const string Nurbs = "Nurbs";
    public const string Unsupported = "Unsupported";

    internal static bool IsKnown(string? kind) =>
        kind is Plane or Cylindrical or Conical or Revolved or Ruled or Hermite or Nurbs or Unsupported;
}

/// <summary>The <see cref="BRepDef.Kind"/> strings. Wire format: never rename one.</summary>
public static class BRepKinds
{
    public const string Solid = "Solid";
    public const string OpenShell = "OpenShell";

    internal static bool IsKnown(string? kind) => kind is Solid or OpenShell;
}
