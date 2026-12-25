using System;
using System.Collections.Generic;
using System.Linq;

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
/// <see cref="Content"/> is the lenient one.
/// </remarks>
public sealed class DocumentCaptureComparer : IEqualityComparer<DocumentCapture>
{
    /// <summary>The shared instance. The comparer is stateless.</summary>
    public static readonly DocumentCaptureComparer Instance = new DocumentCaptureComparer(content: false);

    /// <summary>
    /// Compares what the captures say of the document: without <see cref="ParameterEntry.Display"/>,
    /// which depends on the language and the units shown, and with unit and spec ids in any version
    /// (<see cref="TypeIds"/>). A shape equals its own summary (<see cref="GeometryBlob.IsSummaryOnly"/>),
    /// because the key is the shape's hash. A node whose face materials a summary left out does not equal the node
    /// that lists them, because they may have changed. Two summaries that both left them out are equal:
    /// <see cref="GeometryChanges.Classify(NodeGeometry, NodeGeometry)"/> tells that case apart. Names still count, because most are the user's own.
    /// <see cref="DocumentCapture.Scope"/> and <see cref="DocumentCapture.ScopeManifestHash"/> do not: they say
    /// what was asked. What another scope left out or added still counts, as do coverage and warnings.
    /// A <see cref="ParameterEntry.Spec"/> that only one of them has does not count, because older captures did not
    /// record it. So two captures that each equal a third one can still differ from each other, in a spec.
    /// </summary>
    public static readonly DocumentCaptureComparer Content = new DocumentCaptureComparer(content: true);

    private readonly bool _content;

    private DocumentCaptureComparer(bool content) => _content = content;

    public bool Equals(DocumentCapture? x, DocumentCapture? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;

        return Str(x.Kind, y.Kind)
               && x.SchemaVersion == y.SchemaVersion
               && Str(x.Source, y.Source)
               && Str(x.RevitVersion, y.RevitVersion)
               && SameInstant(x.CapturedUtc, y.CapturedUtc)
               && (_content || Str(x.ScopeManifestHash, y.ScopeManifestHash))
               && DictEquals(x.Nodes, y.Nodes, NodeEquals)
               && DictEquals(x.Geometry, y.Geometry, KeyedBlobEquals)
               && DictEquals(x.Types, y.Types, TypeDefEquals)
               && CoverageEquals(x.Coverage, y.Coverage)
               && (_content || ScopeEquals(x.Scope, y.Scope))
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
        if (!_content)
            hash = Mix(hash, StrHash(obj.ScopeManifestHash));

        // Counts only, as FamilyReferenceComparer does: consistent with Equals, and cheap.
        hash = Mix(hash, obj.Nodes?.Count ?? -1);
        hash = Mix(hash, obj.Geometry?.Count ?? -1);
        hash = Mix(hash, obj.Types?.Count ?? -1);
        hash = Mix(hash, obj.Coverage?.Classes?.Count ?? -1);
        if (!_content)
            hash = Mix(hash, StrHash(obj.Scope?.Geometry));
        hash = Mix(hash, obj.Warnings?.Count ?? -1);
        return hash;
    }

    // ---- per-type comparisons ----

    private static bool TypeDefEquals(TypeDef? a, TypeDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Base, b.Base) && DictEquals(a.Values, b.Values, (p, q) => p == q);
    }

    private static bool CoverageEquals(CaptureCoverage? a, CaptureCoverage? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return DictEquals(a.Classes, b.Classes, ClassCoverageEquals)
               && ListEquals(a.NotCaptured, b.NotCaptured, NotCapturedEquals);
    }

    internal static bool ScopeEquals(CaptureScope? a, CaptureScope? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return a.AllElements == b.AllElements && Str(a.Geometry, b.Geometry) && a.RebuildTested == b.RebuildTested
               && a.DrillDepth == b.DrillDepth && a.Members == b.Members && a.Parameters == b.Parameters
               && a.Switches().SequenceEqual(b.Switches())
               && SelectionEquals(a.Selection, b.Selection)
               && FetchedEquals(a.Fetched, b.Fetched);
    }

    private static bool FetchedEquals(FetchRecord? a, FetchRecord? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Direction, b.Direction) && a.Depth == b.Depth && a.Limit == b.Limit && a.CutAtDepth == b.CutAtDepth
               && Str(a.SourceSha256, b.SourceSha256) && a.FromSlice == b.FromSlice;
    }

    private static bool SelectionEquals(ScopeSelection? a, ScopeSelection? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return ListEquals(a.Classes, b.Classes, Str)
               && ListEquals(a.Categories, b.Categories, Str)
               && ListEquals(a.Views, b.Views, Str)
               && ListEquals(a.UniqueIds, b.UniqueIds, Str);
    }

    private static bool ClassCoverageEquals(ClassCoverage? a, ClassCoverage? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return a.Present == b.Present && a.Captured == b.Captured && a.GeometryOnly == b.GeometryOnly && a.Stub == b.Stub;
    }

    private static bool NotCapturedEquals(NotCapturedArea? a, NotCapturedArea? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Area, b.Area) && Str(a.Reason, b.Reason) && ListEquals(a.Members, b.Members, Str);
    }

    private bool NodeEquals(Node? a, Node? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Class, b.Class)
               && Str(a.Category, b.Category)
               && Str(a.Name, b.Name)
               && a.Stub == b.Stub && a.ElementId == b.ElementId
               && DictEquals(a.Members, b.Members, NodeValueEquals)
               && ListEquals(a.Parameters, b.Parameters, ParameterEquals)
               && NodeGeometryEquals(a.Geometry, b.Geometry);
    }

    private bool ParameterEquals(ParameterEntry? a, ParameterEntry? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Kind, b.Kind)
               && Str(a.Key, b.Key)
               && Str(a.StorageType, b.StorageType)
               && NodeValueEquals(a.Value, b.Value)
               && (_content ? SameSpec(a.Spec, b.Spec) : Str(a.Spec, b.Spec) && Str(a.Display, b.Display));
    }

    /// <summary>Absent is "not recorded", which says nothing that could differ.</summary>
    private static bool SameSpec(string? a, string? b) => a is null || b is null || TypeIds.Same(a, b);

    private bool NodeValueEquals(ValueNode? a, ValueNode? b) => ValueEquals(a, b, _content);

    private static bool ValueEquals(ValueNode? a, ValueNode? b) => ValueEquals(a, b, content: false);

    private static bool ValueEquals(ValueNode? a, ValueNode? b, bool content)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        bool Inner(ValueNode? x, ValueNode? y) => ValueEquals(x, y, content);

        return Str(a.Kind, b.Kind)
               && Dbl(a.AsDouble, b.AsDouble)
               && a.AsInteger == b.AsInteger
               && a.AsBool == b.AsBool
               && (Str(a.AsString, b.AsString) || (content && a.Kind == ValueKinds.TypeId && TypeIds.Same(a.AsString, b.AsString)))
               && Str(a.Ref, b.Ref)
               && Str(a.TypeName, b.TypeName)
               && DictEquals(a.Members, b.Members, Inner)
               && ListEquals(a.Items, b.Items, Inner)
               && a.Ordered == b.Ordered
               && (content ? EntriesEqual(a.Entries, b.Entries) : DictEquals(a.Entries, b.Entries, Inner))
               && Str(a.Reason, b.Reason)
               && a.Count == b.Count;
    }

    /// <summary>The keys of a map can be spec ids.</summary>
    private static bool EntriesEqual(Dictionary<string, ValueNode>? a, Dictionary<string, ValueNode>? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a.Count != b.Count) return false;

        var pairs = TypeIds.Pair(a.Keys, b.Keys);
        return a.All(e => pairs.TryGetValue(e.Key, out var other) && ValueEquals(e.Value, b[other], content: true));
    }

    /// <summary>Two blobs under one key.</summary>
    private bool KeyedBlobEquals(GeometryBlob? a, GeometryBlob? b) =>
        (_content && a is not null && b is not null && a.IsSummaryOnly() != b.IsSummaryOnly()) || BlobEquals(a, b);

    internal static bool BlobEquals(GeometryBlob? a, GeometryBlob? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return SummaryEquals(a.Summary, b.Summary)
               && ListEquals(a.Solids, b.Solids, BRepEquals)
               && ListEquals(a.Meshes, b.Meshes, MeshEquals)
               && ListEquals(a.Primitives, b.Primitives, PrimitiveEquals)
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

    internal static bool NodeGeometryEquals(NodeGeometry? a, NodeGeometry? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return ListEquals(a.Shapes, b.Shapes, PlacedShapeEquals)
               && BoxEquals(a.Box, b.Box);
    }

    private static bool PlacedShapeEquals(PlacedShape? a, PlacedShape? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Shape, b.Shape)
               && TransformEquals(a.Placement, b.Placement)
               && Str(a.PlacementHash, b.PlacementHash)
               && ListEquals(a.FaceMaterials, b.FaceMaterials, Str);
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
               && a.IsVoid == b.IsVoid
               && ListEquals(a.Edges, b.Edges, EdgeEquals)
               && ListEquals(a.Faces, b.Faces, FaceEquals)
               && ListEquals(a.BuildOrder, b.BuildOrder, (p, q) => p == q)
               && MeshEquals(a.Fallback, b.Fallback);
    }

    private static bool EdgeEquals(EdgeDef? a, EdgeDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return a.Id == b.Id
               && PrimitiveEquals(a.Curve, b.Curve);
    }

    private static bool FaceEquals(FaceDef? a, FaceDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return PrimitiveEquals(a.Surface, b.Surface)
               && a.OrientationMatchesSurface == b.OrientationMatchesSurface
               && ListEquals(a.Loops, b.Loops, LoopEquals)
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

    private static bool PrimitiveEquals(PrimitiveDef? a, PrimitiveDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Type, b.Type)
               && DictEquals(a.Members, b.Members, ValueEquals);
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
