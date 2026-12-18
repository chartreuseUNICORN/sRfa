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
/// Hashed: B-rep kind, edges, faces, the triangles of a face whose surface is unsupported, and
/// <see cref="GeometryBlob.Meshes"/>. Not hashed: <see cref="BRepDef.Fallback"/>,
/// <see cref="GeometryBlob.Summary"/>, <see cref="GeometryBlob.Sat"/> and
/// <see cref="FaceDef.Material"/>. The input need not be in canonical order.
/// </remarks>
public static class GeometryHasher
{
    /// <summary>The <see cref="DocumentCapture.Geometry"/> key for these solids and meshes, in any order.</summary>
    /// <exception cref="ArgumentException">A B-rep or mesh is malformed; see <see cref="BRepCanonicalizer"/>.</exception>
    public static string Shape(IEnumerable<BRepDef> solids, IEnumerable<MeshDef> meshes)
    {
        if (solids is null) throw new ArgumentNullException(nameof(solids));
        if (meshes is null) throw new ArgumentNullException(nameof(meshes));

        var text = new StringBuilder("srvt-shape-1\n");
        foreach (var solid in solids.Select(BRepCanonicalizer.Text).OrderBy(t => t, StringComparer.Ordinal))
            text.Append(solid);
        foreach (var mesh in meshes.Select(BRepCanonicalizer.Text).OrderBy(t => t, StringComparer.Ordinal))
            text.Append("M ").Append(mesh).Append('\n');

        return Sha256(text.ToString());
    }

    /// <inheritdoc cref="Shape(IEnumerable{BRepDef}, IEnumerable{MeshDef})"/>
    public static string Shape(GeometryBlob blob)
    {
        if (blob is null) throw new ArgumentNullException(nameof(blob));
        return Shape(blob.Solids, blob.Meshes);
    }

    /// <summary>The <see cref="NodeGeometry.PlacementHash"/> for a placement.</summary>
    public static string Placement(TransformDef placement)
    {
        if (placement is null) throw new ArgumentNullException(nameof(placement));
        return Sha256("srvt-placement-1\n" + GeometryText.Transform(placement) + "\n");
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
