// Compiled into tests/sRvt.Reflection.Tests as well, against its RevitStubs.cs.
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace sRvt.Geometry;

/// <summary>
/// Decides what becomes of the materials asked for when a shape is put into a document: one for every
/// face, or one per face; null is none.
/// </summary>
internal static class FaceMaterials
{
    /// <summary>The same list with null for each material the document lacks, and a problem that counts them.</summary>
    public static IReadOnlyList<T?>? Known<T>(IReadOnlyList<T?>? materials, Func<T, bool> exists, ICollection<string> problems)
        where T : class
    {
        if (materials is null)
            return null;

        var known = materials.Select(m => m is not null && exists(m) ? m : null).ToList();
        var missing = materials.Where((m, i) => m is not null && known[i] is null).Count();
        if (missing == 0)
            return materials;

        problems.Add((materials.Count == 1
            ? "The document does not have the material of the faces"
            : $"The document does not have the materials of {missing} of {materials.Count} faces") + "; they are left without one.");
        return known;
    }

    /// <summary>The one material that all faces share. Null when they differ or have none.</summary>
    /// <param name="materials">One for every face, or one per face.</param>
    /// <param name="lost">Whether faces have materials that one for all cannot give.</param>
    public static T? Shared<T>(IReadOnlyList<T?>? materials, out bool lost)
        where T : class
    {
        var shared = materials is { Count: > 0 } && materials.All(m => Equals(m, materials[0])) ? materials[0] : null;
        lost = shared is null && materials?.Any(m => m is not null) == true;
        return shared;
    }

    /// <summary>
    /// Which of some faces a face lies on, by position: the one that most points inside it are on. Null
    /// when none of them is on any.
    /// </summary>
    /// <param name="face">The face to look for.</param>
    /// <param name="faces">The faces to look among.</param>
    /// <param name="likely">Looked at first. It saves time when right and changes nothing when wrong.</param>
    /// <remarks>Points inside a face, because a point on an edge lies on two.</remarks>
    public static int? Find(Face face, IReadOnlyList<Face> faces, int likely)
    {
        var points = SolidDistance.Inside(face);
        int? best = null;
        var most = 0;
        foreach (var i in Enumerable.Range(0, faces.Count).OrderBy(i => i == likely ? 0 : 1))
        {
            if (most == points.Count)
                break;

            var on = points.Count(p => SolidDistance.ToFace(faces[i], p) is { } distance && RebuildCheck.IsClose(distance));
            if (on > most)
                (best, most) = (i, on);
        }

        return best;
    }
}
