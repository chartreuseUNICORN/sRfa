using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Reflection;
using sRvt.Reflection.Binding;

namespace sRvt.Geometry;

/// <summary>
/// What reflection cannot find out about Revit's geometry types, as data. This is the only file of
/// the library that names a concrete curve, surface, point or polyline type. The other files name
/// only the general kinds (instance, solid, mesh, face, edge, curve, surface), and the rebuilder
/// <see cref="NurbsSurfaceData"/>: not a kind of surface but the arguments of the one
/// <c>BRepBuilder</c> call that takes any surface's NURBS form.
/// </summary>
/// <remarks>
/// A missing entry costs an exact rebuild (the shape falls back to a mesh). A wrong one is caught when
/// the object is read back, as far as its members show it; see <see cref="BindingCatalog"/>.
/// </remarks>
internal static class GeometryCatalog
{
    private const string Db = "Autodesk.Revit.DB.";

    /// <summary>The member a surface carries when it can only be rebuilt as a NURBS: <c>ExportUtils.GetNurbsSurfaceDataForSurface</c>.</summary>
    public const string NurbsMember = "GetNurbsSurfaceDataForSurface";

    /// <summary>The member a free curve carries when no factory recreates it: its tessellated points.</summary>
    public const string TessellationMember = "Tessellate";

    /// <summary>What a tessellated curve is rebuilt as, and the member that holds the points.</summary>
    public const string PolylineType = Db + "PolyLine";

    public const string PolylineMember = "GetCoordinates";

    /// <summary>What joins two points, created from its recorded end points alone.</summary>
    public const string SegmentType = Db + "Line";

    /// <summary>
    /// The geometry objects that are nothing but points, for which Revit has no common base: how to
    /// get at the points and how to move one.
    /// </summary>
    private static readonly PointForm[] PointForms =
    {
        PointForm.Of<Autodesk.Revit.DB.Point>(p => new[] { p.Coord }, (p, t) => Autodesk.Revit.DB.Point.Create(t.OfPoint(p.Coord)), joined: false),
        PointForm.Of<PolyLine>(p => p.GetCoordinates(), (p, t) => p.GetTransformed(t), joined: true)
    };

    /// <summary>Null for an object that is more than points.</summary>
    public static PointForm? Points(GeometryObject item) => PointForms.FirstOrDefault(f => f.Type.IsInstanceOfType(item));

    /// <summary>
    /// Members that are not read: what says where an object came from rather than what it is, and
    /// what follows from other members.
    /// </summary>
    public static readonly string[] Denied =
    {
        "GetHashCode", "ToString",
        // Where it came from. A rebuilt object differs in these though its shape is the same.
        "Id", "IsElementGeometry", "IsReadOnly", "IsValidObject", "Reference", "GraphicsStyleId", "Visibility",
        // Derived from the rest, some of it approximately.
        "ApproximateLength", "Length", "Period", "IsCyclic", "IsClosed", "isRational", "IsRational",
        "GetBoundingBoxUV", "GetFrameOfReference", "GetOutline", "NumberOfCoordinates",
        "RevolvedSurface.GetProfileCurve", // GetProfileCurveInWorldCoordinates, in the surface's own frame
        // On NurbsSurfaceData, and from Revit 2026 only.
        "GetNumberOfControlPoints", "GetNumberOfKnotsU", "GetNumberOfKnotsV", "GetNumberOfWeights"
    };

    /// <summary>The binder's data (see <see cref="BindingCatalog"/>).</summary>
    public static BindingCatalog Create()
    {
        var catalog = new BindingCatalog();

        // Parameter names of every curve factory. An unbound arc or ellipse records no end
        // parameters; it is made as a whole turn, which Revit turns into an unbound curve.
        catalog.Aliases[Db + "Curve"] = new Dictionary<string, string>
        {
            ["endpoint1"] = "GetEndPoint/0",
            ["endpoint2"] = "GetEndPoint/1",
            ["end0"] = "GetEndPoint/0",
            ["end1"] = "GetEndPoint/1",
            ["startAngle"] = "GetEndParameter/0|=0",
            ["endAngle"] = "GetEndParameter/1|=6.2831853071795862",
            ["startParameter"] = "GetEndParameter/0|=0",
            ["endParameter"] = "GetEndParameter/1|=6.2831853071795862",
            ["xAxis"] = "XDirection",
            ["yAxis"] = "YDirection",
            ["xRadius"] = "RadiusX",
            ["yRadius"] = "RadiusY",
            ["controlPoints"] = "CtrlPoints|ControlPoints",
            // The settable properties of HermiteSplineTangents.
            ["StartTangent"] = "Tangents/0",
            ["EndTangent"] = "Tangents/-1"
        };

        // A surface's coordinate frame, which its factories take as one Frame.
        catalog.Aliases[Db + "Surface"] = new Dictionary<string, string>
        {
            ["vec1"] = "XDir|XVec",
            ["vec2"] = "YDir|YVec",
            ["vec3"] = "Axis|Normal",
            ["basisX"] = "XDir|XVec",
            ["basisY"] = "YDir|YVec",
            ["BasisX"] = "XDir|XVec",
            ["BasisY"] = "YDir|YVec",
            ["BasisZ"] = "Axis|Normal",
            ["profileCurve"] = "GetProfileCurveInWorldCoordinates|GetFirstProfileCurve|GetSecondProfileCurve",
            ["profileCurve1"] = "GetFirstProfileCurve",
            ["profileCurve2"] = "GetSecondProfileCurve",
            ["point"] = "GetSecondProfilePoint|GetFirstProfilePoint"
        };

        catalog.Aliases[Db + "NurbsSurfaceData"] = new Dictionary<string, string> { ["bReverseOrientation"] = "ReverseOrientation" };

        // Keeps the origin, so the recorded parameters mean the same points again.
        catalog.Pinned[SegmentType] = "CreateUnbound(origin,direction)";
        catalog.Adjustments[Db + "Curve"] = new BindingAdjustment("MakeBound", "GetEndParameter/0", "GetEndParameter/1");

        catalog.Conversions[Db + "HermiteSpline"] = spline => HermiteConversion.ToBSpline(spline, Db + "NurbSpline");

        catalog.Conversions[Db + "RuledSurface"] = surface => RuledConversion.CurveFirst(surface, OrientationMember);

        // The rebuilder turns the face around instead, as no factory takes the orientation.
        catalog.NotCompared.Add(OrientationMember);
        catalog.NotCompared.Add(NurbsMember);
        catalog.NotCompared.Add(TessellationMember);
        return catalog;
    }

    public const string OrientationMember = "OrientationMatchesParametricOrientation";

    /// <summary>
    /// Records of types a model may not contain, for <see cref="GeometryRoundTrip"/>. Only what the
    /// factory needs is given; the round trip reads the rest from the created object.
    /// </summary>
    public static IEnumerable<PrimitiveDef> Samples()
    {
        var origin = Point(1, 2, 3);
        ValueNode x = Point(1, 0, 0), y = Point(0, 1, 0), z = Point(0, 0, 1);
        var points = List(Point(0, 0, 0), Point(3, 4, 0), Point(7, 3, 1), Point(10, 0, 0));
        var part = Ends(0.25, 2);

        yield return Primitive("Line", ("Origin", origin), ("Direction", x), ("GetEndParameter", Ends(-1, 5)));
        yield return Primitive("Arc", ("Center", origin), ("Radius", Number(2)), ("XDirection", x), ("YDirection", y), ("GetEndParameter", part));
        yield return Primitive("Arc", ("Center", origin), ("Radius", Number(2)), ("XDirection", x), ("YDirection", y));
        yield return Primitive("Ellipse", ("Center", origin), ("RadiusX", Number(3)), ("RadiusY", Number(2)),
            ("XDirection", x), ("YDirection", y), ("GetEndParameter", part));
        yield return Primitive("CylindricalHelix", ("BasePoint", origin), ("Radius", Number(2)), ("XVector", x), ("ZVector", z),
            ("Pitch", Number(1)), ("GetEndParameter", Ends(0, 9)));
        yield return Primitive("NurbSpline", ("Degree", ValueNode.FromInteger(3)), ("CtrlPoints", points),
            ("Knots", List(Number(0), Number(0), Number(0), Number(0), Number(1), Number(1), Number(1), Number(1))),
            ("Weights", List(Number(1), Number(2), Number(1), Number(1))));
        yield return Primitive("HermiteSpline", ("ControlPoints", points), ("IsPeriodic", ValueNode.FromBool(false)));
        // Two points and unit tangents: everything an explicit tangency needs is in the record.
        yield return Primitive("HermiteSpline", ("ControlPoints", List(Point(0, 0, 0), Point(4, 1, 0))), ("IsPeriodic", ValueNode.FromBool(false)),
            ("Tangents", List(x, y)));
        // The point is off the arc's axis, or Revit would make a cone of it.
        yield return Primitive("RuledSurface", ("GetFirstProfileCurve", ValueNode.Null()), ("GetFirstProfilePoint", Point(5, 2, 3)),
            ("GetSecondProfileCurve", ValueNode.FromObject(Db + "Arc", Primitive("Arc", ("Center", Point(1, 2, 8)), ("Radius", Number(2)),
                ("XDirection", x), ("YDirection", y), ("GetEndParameter", part)).Members)));
        yield return Primitive("Point", ("Coord", origin));
        yield return Primitive("PolyLine", (PolylineMember, points));
    }

    private static PrimitiveDef Primitive(string type, params (string Name, ValueNode Value)[] members)
    {
        var primitive = new PrimitiveDef { Type = Db + type };
        foreach (var (name, value) in members)
            primitive.Members[name] = value;
        return primitive;
    }

    private static ValueNode Number(double value) => ValueNode.FromDouble(value);

    private static ValueNode List(params ValueNode[] items) => ValueNode.FromList(new List<ValueNode>(items), ordered: true);

    private static ValueNode Ends(double start, double end) =>
        ValueNode.FromMap(new Dictionary<string, ValueNode>(StringComparer.Ordinal) { ["0"] = Number(start), ["1"] = Number(end) });

    private static ValueNode Point(double x, double y, double z) => ValueNode.FromObject(Db + "XYZ",
        new Dictionary<string, ValueNode>(StringComparer.Ordinal) { ["X"] = Number(x), ["Y"] = Number(y), ["Z"] = Number(z) });
}

/// <summary>See <see cref="GeometryCatalog.Points"/>.</summary>
internal sealed class PointForm
{
    private PointForm(Type type, Func<GeometryObject, IList<XYZ>> read, Func<GeometryObject, Transform, GeometryObject> place, bool joined)
    {
        Type = type;
        Read = read;
        Place = place;
        Joined = joined;
    }

    public Type Type { get; }

    public Func<GeometryObject, IList<XYZ>> Read { get; }

    /// <summary>The caller holds both: see <see cref="Held"/>.</summary>
    public Func<GeometryObject, Transform, GeometryObject> Place { get; }

    /// <summary>Straight segments join the points.</summary>
    public bool Joined { get; }

    public static PointForm Of<T>(Func<T, IList<XYZ>> read, Func<T, Transform, GeometryObject> place, bool joined) where T : GeometryObject =>
        new(typeof(T), o => Held.Call((T)o, read), (o, t) => place((T)o, t), joined);
}
