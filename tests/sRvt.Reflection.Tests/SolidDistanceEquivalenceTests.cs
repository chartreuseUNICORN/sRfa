using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Geometry;

namespace sRvt.Reflection.Tests;

/// <summary>
/// <see cref="SolidDistance.Between"/> gives bit for bit what it gave before it stopped measuring early: its value
/// is written into the text of a capture's problems. The way before is copied here, as it was in December 2026.
/// </summary>
public class SolidDistanceEquivalenceTests
{
    private sealed class RevitRefused : Exception;

    /// <summary>What a face or an edge can measure: near and far, about <see cref="Touching"/>, none, not a number, an exception.</summary>
    private static readonly double?[] Values =
    [
        0, -0.0, 0, -0.0, 0, 5e-10, 1e-9, 1e-9, 2e-9, 1e-7, 1e-6, 3e-6, 1e-3, 0.01, 0.25, 0.5, 0.5, 3, 40,
        null, double.NaN, double.PositiveInfinity, -1 // -1 throws
    ];

    private static Solid OneFace(double? distance)
    {
        var solid = new Solid();
        solid.Faces.Add(new Face { OnProject = _ => distance });
        return solid;
    }

    [Fact]
    public void Signed_zero_and_not_a_number_are_kept_as_before()
    {
        double?[] distances = [0.0, -0.0, double.NaN, 1.0, null];
        foreach (var x in distances)
        {
            foreach (var y in distances)
            {
                var (a, b) = (OneFace(x), OneFace(y));
                BitConverter.DoubleToInt64Bits(SolidDistance.Between(a, b))
                    .Should().Be(BitConverter.DoubleToInt64Bits(Old.Between(a, b)), $"{x} and {y}");
            }
        }

        BitConverter.DoubleToInt64Bits(SolidDistance.Between(OneFace(0.0), OneFace(-0.0))).Should().Be(0);
    }

    private const double Touching = 1e-9;

    private static int _measured;

    private static double? Pick(int seed, XYZ point, int spread)
    {
        _measured++;
        var hash = unchecked((int)(BitConverter.DoubleToInt64Bits(point.X * 7919 + point.Y * 104729 + point.Z * 31) % 1000003) + seed * 7);
        var index = (hash & int.MaxValue) % spread;
        var value = Values[index];
        return value is -1 ? throw new RevitRefused() : value;
    }

    /// <param name="spread">How many of <see cref="Values"/> it can measure: the first few touch.</param>
    private static Solid Random(Random random, int spread)
    {
        var solid = new Solid();
        for (int i = 0, edges = random.Next(1, 4); i < edges; i++)
        {
            var seed = random.Next();
            solid.Edges.Add(new Edge(new Curve { OnDistance = p => Pick(seed, p, spread) ?? throw new RevitRefused() }));
        }

        for (int i = 0, faces = random.Next(1, 5); i < faces; i++)
        {
            var seed = random.Next();
            var lift = random.Next(3) * 0.125;
            solid.Faces.Add(new Face
            {
                OnEvaluate = at => new XYZ(at.U + seed % 5, at.V, lift),
                OnProject = p => Pick(seed, p, spread)
            });
        }

        return solid;
    }

    [Fact]
    public void Every_random_pair_measures_as_it_did_before_and_measures_less()
    {
        var random = new Random(20261221);
        int before = 0, after = 0, finite = 0, aboveTouching = 0;
        for (var round = 0; round < 3000; round++)
        {
            // Mostly near, as rebuilt solids are, sometimes anything.
            var spread = round % 4 == 0 ? Values.Length : random.Next(3, 12);
            var (a, b) = (Random(random, spread), Random(random, spread));

            _measured = 0;
            var old = Old.Between(a, b);
            before += _measured;
            _measured = 0;
            var now = SolidDistance.Between(a, b);
            after += _measured;

            BitConverter.DoubleToInt64Bits(now).Should().Be(BitConverter.DoubleToInt64Bits(old), $"round {round}");
            if (!double.IsInfinity(old))
                finite++;
            if (old > Touching && !double.IsInfinity(old))
                aboveTouching++;
        }

        // The cases that matter were met: finite distances, above and below the touching distance.
        finite.Should().BeGreaterThan(300);
        aboveTouching.Should().BeGreaterThan(100);
        after.Should().BeLessThan(before);
    }

    /// <summary>The way before, word for word but for the stubs.</summary>
    private static class Old
    {
        private const int Steps = 8;

        public static double Between(Solid a, Solid b)
        {
            try
            {
                return Math.Max(Furthest(a, b), Furthest(b, a));
            }
            catch (Exception)
            {
                return double.PositiveInfinity;
            }
        }

        private static double Furthest(Solid from, Solid to)
        {
            var faces = Boundary.Faces(to);
            var curves = Boundary.Edges(to).Select(e => e.AsCurve()).ToList();
            return Points(from).Select(p => Nearest(p, faces, curves)).DefaultIfEmpty(double.PositiveInfinity).Max();
        }

        private static IEnumerable<XYZ> Points(Solid solid)
        {
            foreach (var edge in Boundary.Edges(solid))
            {
                for (var i = 0; i <= Steps; i++)
                    yield return edge.Evaluate((double)i / Steps);
            }

            foreach (var face in Boundary.Faces(solid))
            {
                foreach (var point in SolidDistance.Inside(face))
                    yield return point;
            }
        }

        private static double Nearest(XYZ point, List<Face> faces, List<Curve> curves)
        {
            var nearest = double.PositiveInfinity;
            foreach (var measure in faces.Select(f => (Func<double?>)(() => SolidDistance.ToFace(f, point)))
                         .Concat(curves.Select(c => (Func<double?>)(() => c.Distance(point)))))
            {
                if (Measured(measure) is { } distance && distance < nearest)
                    nearest = distance;
                if (nearest <= Touching)
                    break;
            }

            return nearest;
        }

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
}
