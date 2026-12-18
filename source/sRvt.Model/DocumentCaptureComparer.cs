using System;
using System.Collections.Generic;

namespace sRvt;

/// <summary>
/// Structural equality for <see cref="DocumentCapture"/> and everything beneath it, including the
/// recursive <see cref="ValueNode"/>.
/// </summary>
/// <remarks>
/// Same contract as <see cref="FamilyReferenceComparer"/>, deliberately: a round-trip oracle for
/// a byte-identity format, so strict rather than lenient. Strings compare ordinally, doubles by
/// the text the writer emits for them (bit pattern, with <c>-0.0</c> = <c>0.0</c> and NaN = NaN),
/// <see cref="DateTime"/> on ticks <i>and</i> kind, list order is significant, and
/// dictionaries compare by key ignoring insertion order (the canonical writer sorts keys).
/// <see cref="DocumentCapture.CapturedUtc"/> is compared, not ignored, because
/// <see cref="FamilyReferenceComparer"/> compares its <see cref="FamilyReference.CapturedUtc"/>:
/// this answers "same bytes", and the timestamp is bytes. Null-tolerant throughout.
/// </remarks>
public sealed class DocumentCaptureComparer : IEqualityComparer<DocumentCapture>
{
    /// <summary>The shared instance. The comparer is stateless.</summary>
    public static readonly DocumentCaptureComparer Instance = new DocumentCaptureComparer();

    public bool Equals(DocumentCapture? x, DocumentCapture? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;

        return Str(x.Kind, y.Kind)
               && x.SchemaVersion == y.SchemaVersion
               && Str(x.Source, y.Source)
               && Str(x.RevitVersion, y.RevitVersion)
               && SameInstant(x.CapturedUtc, y.CapturedUtc)
               && Str(x.ScopeManifestHash, y.ScopeManifestHash)
               && DictEquals(x.Nodes, y.Nodes, NodeEquals)
               && DictEquals(x.Geometry, y.Geometry, BlobEquals)
               && ListEquals(x.Warnings, y.Warnings, Str);
    }

    public int GetHashCode(DocumentCapture obj)
    {
        if (obj is null) throw new ArgumentNullException(nameof(obj));

        var hash = Seed;
        hash = Mix(hash, StrHash(obj.Kind));
        hash = Mix(hash, obj.SchemaVersion);
        hash = Mix(hash, StrHash(obj.Source));
        hash = Mix(hash, StrHash(obj.RevitVersion));
        hash = Mix(hash, obj.CapturedUtc?.Ticks.GetHashCode() ?? 0);
        hash = Mix(hash, obj.CapturedUtc is null ? -1 : (int)obj.CapturedUtc.Value.Kind);
        hash = Mix(hash, StrHash(obj.ScopeManifestHash));

        // Counts only, as FamilyReferenceComparer does: consistent with Equals, and cheap.
        hash = Mix(hash, obj.Nodes?.Count ?? -1);
        hash = Mix(hash, obj.Geometry?.Count ?? -1);
        hash = Mix(hash, obj.Warnings?.Count ?? -1);
        return hash;
    }

    // ---- per-type comparisons ----

    private static bool NodeEquals(Node? a, Node? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Class, b.Class)
               && Str(a.Category, b.Category)
               && Str(a.Name, b.Name)
               && a.Stub == b.Stub
               && DictEquals(a.Members, b.Members, ValueEquals)
               && ListEquals(a.Parameters, b.Parameters, ParameterEquals)
               && NodeGeometryEquals(a.Geometry, b.Geometry);
    }

    private static bool ParameterEquals(ParameterEntry? a, ParameterEntry? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Kind, b.Kind)
               && Str(a.Key, b.Key)
               && Str(a.StorageType, b.StorageType)
               && ValueEquals(a.Value, b.Value)
               && Str(a.Display, b.Display);
    }

    private static bool ValueEquals(ValueNode? a, ValueNode? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Kind, b.Kind)
               && Dbl(a.AsDouble, b.AsDouble)
               && a.AsInteger == b.AsInteger
               && a.AsBool == b.AsBool
               && Str(a.AsString, b.AsString)
               && Str(a.Ref, b.Ref)
               && Str(a.TypeName, b.TypeName)
               && DictEquals(a.Members, b.Members, ValueEquals)
               && ListEquals(a.Items, b.Items, ValueEquals)
               && a.Ordered == b.Ordered
               && DictEquals(a.Entries, b.Entries, ValueEquals)
               && Str(a.Reason, b.Reason)
               && a.Count == b.Count;
    }

    private static bool BlobEquals(GeometryBlob? a, GeometryBlob? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return SummaryEquals(a.Summary, b.Summary)
               && ListEquals(a.Solids, b.Solids, BRepEquals)
               && ListEquals(a.Meshes, b.Meshes, MeshEquals)
               && SatEquals(a.Sat, b.Sat);
    }

    private static bool SummaryEquals(GeometrySummary? a, GeometrySummary? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return a.SolidCount == b.SolidCount
               && Dbl(a.Volume, b.Volume)
               && Dbl(a.SurfaceArea, b.SurfaceArea)
               && PointEquals(a.BoundingBoxMin, b.BoundingBoxMin)
               && PointEquals(a.BoundingBoxMax, b.BoundingBoxMax)
               && PointEquals(a.Centroid, b.Centroid)
               && a.FaceCount == b.FaceCount
               && a.EdgeCount == b.EdgeCount
               && DictEquals(a.FaceSurfaceTypes, b.FaceSurfaceTypes, (p, q) => p == q);
    }

    private static bool PointEquals(PointDef? a, PointDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Dbl(a.X, b.X) && Dbl(a.Y, b.Y) && Dbl(a.Z, b.Z);
    }

    private static bool NodeGeometryEquals(NodeGeometry? a, NodeGeometry? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Shape, b.Shape)
               && TransformEquals(a.Placement, b.Placement)
               && Str(a.PlacementHash, b.PlacementHash)
               && a.Modified == b.Modified
               && BoxEquals(a.Box, b.Box);
    }

    private static bool TransformEquals(TransformDef? a, TransformDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return PointEquals(a.Origin, b.Origin)
               && PointEquals(a.BasisX, b.BasisX)
               && PointEquals(a.BasisY, b.BasisY)
               && PointEquals(a.BasisZ, b.BasisZ)
               && Dbl(a.Scale, b.Scale);
    }

    private static bool BoxEquals(BoxDef? a, BoxDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return PointEquals(a.Min, b.Min)
               && PointEquals(a.Max, b.Max);
    }

    private static bool BRepEquals(BRepDef? a, BRepDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Kind, b.Kind)
               && ListEquals(a.Edges, b.Edges, EdgeEquals)
               && ListEquals(a.Faces, b.Faces, FaceEquals)
               && MeshEquals(a.Fallback, b.Fallback);
    }

    private static bool EdgeEquals(EdgeDef? a, EdgeDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return a.Id == b.Id
               && CurveEquals(a.Curve, b.Curve);
    }

    private static bool FaceEquals(FaceDef? a, FaceDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return SurfaceEquals(a.Surface, b.Surface)
               && a.OrientationMatchesSurface == b.OrientationMatchesSurface
               && ListEquals(a.Loops, b.Loops, LoopEquals)
               && Str(a.Material, b.Material)
               && MeshEquals(a.Mesh, b.Mesh);
    }

    private static bool LoopEquals(LoopDef? a, LoopDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return ListEquals(a.CoEdges, b.CoEdges, CoEdgeEquals);
    }

    private static bool CoEdgeEquals(CoEdgeDef? a, CoEdgeDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return a.EdgeId == b.EdgeId
               && a.Reversed == b.Reversed;
    }

    private static bool MeshEquals(MeshDef? a, MeshDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return ListEquals(a.Vertices, b.Vertices, PointEquals)
               && ListEquals(a.Triangles, b.Triangles, (p, q) => p == q);
    }

    private static bool CurveEquals(CurveDef? a, CurveDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Kind, b.Kind)
               && ListEquals(a.Points, b.Points, PointEquals)
               && PointEquals(a.Origin, b.Origin)
               && PointEquals(a.BasisX, b.BasisX)
               && PointEquals(a.BasisY, b.BasisY)
               && PointEquals(a.BasisZ, b.BasisZ)
               && Dbl(a.Radius, b.Radius)
               && Dbl(a.RadiusY, b.RadiusY)
               && Dbl(a.StartParameter, b.StartParameter)
               && Dbl(a.EndParameter, b.EndParameter)
               && Dbl(a.Pitch, b.Pitch)
               && a.Degree == b.Degree
               && ListEquals(a.Knots, b.Knots, Same)
               && ListEquals(a.Weights, b.Weights, Same)
               && ListEquals(a.Tangents, b.Tangents, PointEquals)
               && ListEquals(a.Parameters, b.Parameters, Same)
               && a.Periodic == b.Periodic;
    }

    private static bool SurfaceEquals(SurfaceDef? a, SurfaceDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Kind, b.Kind)
               && PointEquals(a.Origin, b.Origin)
               && PointEquals(a.BasisX, b.BasisX)
               && PointEquals(a.BasisY, b.BasisY)
               && PointEquals(a.BasisZ, b.BasisZ)
               && Dbl(a.Radius, b.Radius)
               && Dbl(a.HalfAngle, b.HalfAngle)
               && CurveEquals(a.Profile, b.Profile)
               && CurveEquals(a.Rail1, b.Rail1)
               && CurveEquals(a.Rail2, b.Rail2)
               && PointEquals(a.RailPoint1, b.RailPoint1)
               && PointEquals(a.RailPoint2, b.RailPoint2)
               && a.CountU == b.CountU
               && a.CountV == b.CountV
               && ListEquals(a.Points, b.Points, PointEquals)
               && a.PeriodicU == b.PeriodicU
               && a.PeriodicV == b.PeriodicV
               && ListEquals(a.ParametersU, b.ParametersU, Same)
               && ListEquals(a.ParametersV, b.ParametersV, Same)
               && ListEquals(a.TangentsU, b.TangentsU, PointEquals)
               && ListEquals(a.TangentsV, b.TangentsV, PointEquals)
               && ListEquals(a.MixedDerivatives, b.MixedDerivatives, PointEquals)
               && a.DegreeU == b.DegreeU
               && a.DegreeV == b.DegreeV
               && ListEquals(a.KnotsU, b.KnotsU, Same)
               && ListEquals(a.KnotsV, b.KnotsV, Same)
               && ListEquals(a.ControlPoints, b.ControlPoints, PointEquals)
               && ListEquals(a.Weights, b.Weights, Same)
               && a.ReverseOrientation == b.ReverseOrientation
               && UvBoundsEquals(a.Envelope, b.Envelope);
    }

    private static bool UvBoundsEquals(UvBoundsDef? a, UvBoundsDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Dbl(a.MinU, b.MinU)
               && Dbl(a.MinV, b.MinV)
               && Dbl(a.MaxU, b.MaxU)
               && Dbl(a.MaxV, b.MaxV);
    }

    private static bool SatEquals(SatBlob? a, SatBlob? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Format, b.Format)
               && Str(a.Sha256, b.Sha256)
               && Str(a.Data, b.Data);
    }

    // ---- primitives (FamilyReferenceComparer's, for the same reasons, except Dbl) ----

    private static bool Str(string? a, string? b) => string.Equals(a, b, StringComparison.Ordinal);

    /// <summary>
    /// Equal exactly when the writer emits the same text. Bit patterns, except that
    /// <c>-0.0</c> equals <c>0.0</c> (both are written "0") and every NaN equals every other
    /// (all are written "NaN"). Unlike <see cref="FamilyReferenceComparer"/>, which stays strict.
    /// </summary>
    private static bool Dbl(double? a, double? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a.Value == 0 && b.Value == 0) return true;
        if (double.IsNaN(a.Value) && double.IsNaN(b.Value)) return true;
        return BitConverter.DoubleToInt64Bits(a.Value) == BitConverter.DoubleToInt64Bits(b.Value);
    }

    /// <summary><see cref="Dbl"/> as a list item comparison.</summary>
    private static bool Same(double a, double b) => Dbl(a, b);

    private static bool SameInstant(DateTime? a, DateTime? b)
    {
        if (a is null || b is null) return a is null && b is null;
        return a.Value.Ticks == b.Value.Ticks && a.Value.Kind == b.Value.Kind;
    }

    private static bool ListEquals<T>(List<T>? a, List<T>? b, Func<T?, T?, bool> item)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Count != b.Count) return false;

        for (var i = 0; i < a.Count; i++)
        {
            if (!item(a[i], b[i])) return false;
        }

        return true;
    }

    private static bool DictEquals<T>(
        Dictionary<string, T>? a,
        Dictionary<string, T>? b,
        Func<T?, T?, bool> value)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Count != b.Count) return false;

        foreach (var kvp in a)
        {
            if (!b.TryGetValue(kvp.Key, out var other)) return false;
            if (!value(kvp.Value, other)) return false;
        }

        return true;
    }

    // ---- hashing (see FamilyReferenceComparer: no System.HashCode on netstandard2.0) ----

    private const int Seed = unchecked((int)2166136261);

    private static int Mix(int hash, int value) => unchecked((hash ^ value) * 16777619);

    private static int StrHash(string? value) =>
        value is null ? 0 : StringComparer.Ordinal.GetHashCode(value);
}
