using System;
using System.Collections;

// Stand-ins for the few Revit members that Boundary.cs, SolidDistance.cs, FaceMaterials.cs and ParameterSpec.cs use. Each does what a test tells it to.
namespace Autodesk.Revit.DB;

internal sealed class XYZ(double x, double y, double z)
{
    public double X { get; } = x;
    public double Y { get; } = y;
    public double Z { get; } = z;
}

internal sealed class UV(double u, double v)
{
    public double U { get; } = u;
    public double V { get; } = v;

    public static UV operator +(UV a, UV b) => new(a.U + b.U, a.V + b.V);
}

internal sealed class BoundingBoxUV
{
    public UV Min { get; } = new(0, 0);
    public UV Max { get; } = new(8, 8);
}

internal sealed class IntersectionResult(double distance)
{
    public double Distance { get; } = distance;
}

internal sealed class Curve
{
    public Func<XYZ, double> OnDistance { get; set; } = _ => double.PositiveInfinity;

    public double Distance(XYZ point) => OnDistance(point);
}

internal sealed class Edge(Curve curve)
{
    public XYZ Evaluate(double parameter) => new(8 * parameter, 0, 0);

    public Curve AsCurve() => curve;
}

internal sealed class Face
{
    public Func<UV, bool> OnIsInside { get; set; } = _ => true;
    public Func<UV, XYZ> OnEvaluate { get; set; } = at => new XYZ(at.U, at.V, 0);
    public Func<XYZ, double?> OnProject { get; set; } = point => Math.Abs(point.Z);

    public BoundingBoxUV GetBoundingBox() => new();

    public bool IsInside(UV at) => OnIsInside(at);

    public XYZ Evaluate(UV at) => OnEvaluate(at);

    public IntersectionResult? Project(XYZ point) => OnProject(point) is { } distance ? new IntersectionResult(distance) : null;
}

internal sealed class Solid
{
    public ArrayList Faces { get; } = new();
    public ArrayList Edges { get; } = new();
}

internal enum StorageType { None, Integer, Double, String, ElementId }

internal sealed class ForgeTypeId(string typeId)
{
    public string TypeId { get; } = typeId;
}

internal sealed class Definition(Func<ForgeTypeId?> dataType)
{
    public ForgeTypeId? GetDataType() => dataType();
}

internal static class UnitUtils
{
    /// <summary>As RevitAPI.xml says: an exception for null. An id without "spec" stands for a category.</summary>
    public static bool IsMeasurableSpec(ForgeTypeId? specTypeId) =>
        specTypeId is null ? throw new ArgumentNullException(nameof(specTypeId)) : specTypeId.TypeId.Contains("spec.aec");
}
