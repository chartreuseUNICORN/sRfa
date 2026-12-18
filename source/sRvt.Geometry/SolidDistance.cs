using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace sRvt.Geometry;

/// <summary>How far two solids are apart where they should coincide.</summary>
/// <remarks>
/// Points of each, inside its faces and along its edges, against the whole boundary of the other. The
/// nearest point of a trimmed face is its foot inside the face or a point on one of its edges, so
/// both are tried: a foot that falls just outside the trim would otherwise be missed, and the point
/// measured to some other face. It is a sample, so a difference between the points can be missed.
/// Whatever cannot be sampled or measured makes the whole distance infinite, never smaller.
/// </remarks>
internal static class SolidDistance
{
    /// <summary>Near enough to stop looking for a nearer face or edge, in feet.</summary>
    private const double Touching = 1e-9;

    private const int Steps = 8;

    /// <summary>The furthest that a sampled point of either solid is from the other, in feet. Infinite when it cannot be measured.</summary>
    public static double Between(Solid a, Solid b)
    {
        try
        {
            return Math.Max(Furthest(a, b), Furthest(b, a));
        }
        catch (Exception)
        {
            // A face has no point to sample, or Revit refuses to evaluate a face or an edge.
            return double.PositiveInfinity;
        }
    }

    private static double Furthest(Solid from, Solid to)
    {
        var faces = to.Faces.Cast<Face>().ToList();
        var curves = to.Edges.Cast<Edge>().Select(e => e.AsCurve()).ToList();
        return Points(from).Select(p => Nearest(p, faces, curves)).DefaultIfEmpty(double.PositiveInfinity).Max();
    }

    /// <exception cref="InvalidOperationException">No point of a face could be found.</exception>
    private static IEnumerable<XYZ> Points(Solid solid)
    {
        foreach (Edge edge in solid.Edges)
        {
            for (var i = 0; i <= Steps; i++)
                yield return edge.Evaluate((double)i / Steps);
        }

        foreach (Face face in solid.Faces)
        {
            // A narrow face can lie between the points of a coarse grid.
            var inside = new List<UV>();
            for (var steps = Steps; inside.Count == 0 && steps <= Steps * 8; steps *= 2)
                inside = Grid(face, steps).Where(face.IsInside).ToList();
            if (inside.Count == 0)
                throw new InvalidOperationException("A face is too narrow to sample.");
            foreach (var at in inside)
                yield return face.Evaluate(at);
        }
    }

    private static IEnumerable<UV> Grid(Face face, int steps)
    {
        var box = face.GetBoundingBox();
        for (var i = 1; i < steps; i++)
        {
            for (var j = 1; j < steps; j++)
                yield return box.Min + new UV((box.Max.U - box.Min.U) * i / steps, (box.Max.V - box.Min.V) * j / steps);
        }
    }

    /// <summary>
    /// To the nearest face or edge that can be measured to. Leaving one out can only make the distance
    /// larger. Infinite when there is none.
    /// </summary>
    private static double Nearest(XYZ point, List<Face> faces, List<Curve> curves)
    {
        var nearest = double.PositiveInfinity;
        foreach (var measure in faces.Select(f => (Func<double?>)(() => f.Project(point)?.Distance))
                     .Concat(curves.Select(c => (Func<double?>)(() => c.Distance(point)))))
        {
            // Not a number is not less than anything.
            if (Measured(measure) is { } distance && distance < nearest)
                nearest = distance;
            if (nearest <= Touching)
                break;
        }

        return nearest;
    }

    /// <summary>Null when Revit finds no nearest point, in whichever way it says so.</summary>
    private static double? Measured(Func<double?> measure)
    {
        try
        {
            return measure();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
