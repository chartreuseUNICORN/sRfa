using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Reflection;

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
    /// <remarks>
    /// Gives exactly what measuring every point to the nearest face or edge would, in the same order, but
    /// stops a point once it cannot raise the furthest so far: see <see cref="Nearest"/>.
    /// </remarks>
    public static double Between(Solid a, Solid b)
    {
        try
        {
            var distance = Furthest(a, b, double.NegativeInfinity);
            // The second direction measures less once it knows the first. Its own furthest is kept apart and the two
            // are joined by Math.Max, as before: that puts +0.0 above -0.0, which comparing with > would not.
            if (!double.IsPositiveInfinity(distance))
                distance = Math.Max(distance, Furthest(b, a, distance));
            GC.KeepAlive(a);
            GC.KeepAlive(b);
            return distance;
        }
        catch (Exception)
        {
            // A face has no point to sample, or Revit refuses to evaluate a face or an edge.
            return double.PositiveInfinity;
        }
    }

    /// <param name="from">Whose points are measured.</param>
    /// <param name="to">What they are measured to.</param>
    /// <param name="known">The furthest of the other direction; negative infinity for none.</param>
    /// <returns>
    /// The furthest point of <paramref name="from"/>, the first of equal ones as before. Where it is not above
    /// <paramref name="known"/> it may be another value that is not above it either.
    /// </returns>
    private static double Furthest(Solid from, Solid to, double known)
    {
        var furthest = double.NegativeInfinity;
        var faces = Boundary.Faces(to);
        var curves = Boundary.Edges(to).Select(e => Held.Call(e, x => x.AsCurve())).ToList();
        var targets = faces.Select(f => (Func<XYZ, double?>)(point => ToFace(f, point)))
            .Concat(curves.Select(c => (Func<XYZ, double?>)(point => Held.Call(c, x => x.Distance(point)))))
            .ToList();
        var any = false;
        var hint = -1;
        foreach (var point in Points(from))
        {
            any = true;
            var nearest = Nearest(point, targets, Math.Max(known, furthest), ref hint);
            if (nearest > furthest)
                furthest = nearest;
            // Nothing can lower it again. The points are still all read: one that cannot be read makes it infinite too.
        }

        GC.KeepAlive(faces);
        GC.KeepAlive(curves);
        return any ? furthest : double.PositiveInfinity;
    }

    /// <exception cref="InvalidOperationException">No point of a face could be found.</exception>
    private static IEnumerable<XYZ> Points(Solid solid)
    {
        foreach (var edge in Boundary.Edges(solid))
        {
            for (var i = 0; i <= Steps; i++)
                yield return Held.Call(edge, e => e.Evaluate((double)i / Steps));
        }

        foreach (var face in Boundary.Faces(solid))
        {
            foreach (var point in Inside(face))
                yield return point;
        }
    }

    /// <summary>Points inside a face, at least one.</summary>
    /// <exception cref="InvalidOperationException">No point of the face could be found.</exception>
    public static List<XYZ> Inside(Face face)
    {
        // A narrow face can lie between the points of a coarse grid.
        var inside = new List<UV>();
        for (var steps = Steps; inside.Count == 0 && steps <= Steps * 8; steps *= 2)
            inside = Grid(face, steps).Where(face.IsInside).ToList();
        if (inside.Count == 0)
            throw new InvalidOperationException("A face is too narrow to sample.");
        var points = inside.Select(face.Evaluate).ToList();
        GC.KeepAlive(face);
        return points;
    }

    /// <summary>From a point to its foot on a face, in feet. Null when it has none.</summary>
    public static double? ToFace(Face face, XYZ point)
    {
        var foot = face.Project(point);
        var distance = foot?.Distance;
        GC.KeepAlive(foot);
        GC.KeepAlive(face);
        return distance;
    }

    private static IEnumerable<UV> Grid(Face face, int steps)
    {
        var box = Held.Call(face, f => f.GetBoundingBox());
        var (min, max) = (Held.Call(box, b => b.Min), Held.Call(box, b => b.Max));
        for (var i = 1; i < steps; i++)
        {
            for (var j = 1; j < steps; j++)
                yield return min + new UV((max.U - min.U) * i / steps, (max.V - min.V) * j / steps);
        }
    }

    /// <summary>
    /// To the nearest face or edge that can be measured to. Leaving one out can only make the distance
    /// larger. Infinite when there is none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Measured in the order given, until one is within <see cref="Touching"/>: that one's distance is the
    /// answer, even where a later one would be nearer still. This is what <see cref="Between"/> reports, so
    /// it must not change.
    /// </para>
    /// <para>
    /// Two shortcuts give a point another value only where the value is at most <paramref name="furthest"/>,
    /// which then stays the furthest: so <see cref="Furthest"/> returns the same number. A point stops once
    /// it is within <paramref name="furthest"/>. And when <paramref name="furthest"/> is at least
    /// <see cref="Touching"/>, the target that settled the point before is measured first: if it is within
    /// <paramref name="furthest"/> nothing else is measured, and otherwise it starts the nearest so far,
    /// which is what the order given would have reached by then or more, and is not measured again.
    /// </para>
    /// </remarks>
    /// <param name="point">The point.</param>
    /// <param name="targets">Faces, then edges; null when Revit gives none.</param>
    /// <param name="furthest">The furthest point so far; negative infinity for none.</param>
    /// <param name="hint">The target that settled the point before; -1 for none. Receives this point's.</param>
    private static double Nearest(XYZ point, List<Func<XYZ, double?>> targets, double furthest, ref int hint)
    {
        var nearest = double.PositiveInfinity;
        var stop = Math.Max(furthest, Touching);
        var first = furthest >= Touching ? hint : -1;
        if (first >= 0)
        {
            // Not a number is not less than anything.
            if (Measured(targets[first], point) is { } distance && distance < nearest)
                nearest = distance;
            if (nearest <= furthest)
                return nearest;
        }

        for (var i = 0; i < targets.Count; i++)
        {
            if (i == first)
                continue;
            if (Measured(targets[i], point) is { } distance && distance < nearest)
            {
                nearest = distance;
                hint = i;
            }

            if (nearest <= stop)
                break;
        }

        return nearest;
    }

    /// <summary>Null when Revit finds no nearest point, in whichever way it says so.</summary>
    private static double? Measured(Func<XYZ, double?> measure, XYZ point)
    {
        try
        {
            return measure(point);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
