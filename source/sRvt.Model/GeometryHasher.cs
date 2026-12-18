using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace sRvt;

/// <summary>
/// The identities a capture gives geometry (docs/GEOMETRY-PLAN.md, "Hashes"): lowercase hex sha256
/// over canonical text with every number rounded to 1e-9. The same on every runtime.
/// </summary>
/// <remarks>
/// Hashed: B-rep kind, edges, faces, the triangles of a face with no surface,
/// <see cref="GeometryBlob.Meshes"/> and <see cref="GeometryBlob.Primitives"/>. Not hashed: <see cref="BRepDef.Fallback"/>,
/// <see cref="BRepDef.BuildOrder"/>, <see cref="BRepDef.IsVoid"/>,
/// <see cref="GeometryBlob.Summary"/> and <see cref="GeometryBlob.Sat"/>. The input need not be in canonical order.
/// </remarks>
public static class GeometryHasher
{
    /// <summary>The <see cref="DocumentCapture.Geometry"/> key for this blob.</summary>
    /// <exception cref="ArgumentException">Something in it is malformed; see <see cref="BRepCanonicalizer"/>.</exception>
    public static string Shape(GeometryBlob blob)
    {
        if (blob is null) throw new ArgumentNullException(nameof(blob));
        return Sha256("srvt-shape-1\n" + BRepCanonicalizer.Text(blob, GeometryText.Exact));
    }

    /// <summary>The <see cref="PlacedShape.PlacementHash"/> for a placement.</summary>
    public static string Placement(TransformDef placement)
    {
        if (placement is null) throw new ArgumentNullException(nameof(placement));
        return Sha256("srvt-placement-1\n" + GeometryText.Exact.Transform(placement) + "\n");
    }

    /// <summary>The same shapes in the order <see cref="NodeGeometry.Shapes"/> is written in.</summary>
    public static List<PlacedShape> Order(IEnumerable<PlacedShape> shapes)
    {
        if (shapes is null) throw new ArgumentNullException(nameof(shapes));
        return shapes
            .OrderBy(s => s.Shape, StringComparer.Ordinal)
            .ThenBy(s => s.PlacementHash, StringComparer.Ordinal)
            .ThenBy(s => s.FaceMaterials is null ? "" : string.Join("\n", s.FaceMaterials), StringComparer.Ordinal)
            .ToList();
    }

    private static string Sha256(string text)
    {
        using var sha = SHA256.Create();
        var hex = new StringBuilder(64);
        foreach (var b in sha.ComputeHash(Encoding.UTF8.GetBytes(text)))
            hex.Append("0123456789abcdef"[b >> 4]).Append("0123456789abcdef"[b & 15]);
        return hex.ToString();
    }
}
