using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Geometry;

namespace sRvt.Reflection.Tests;

/// <summary>The B-spline has to be the same curve at the same parameters, not a fit of it.</summary>
public class HermiteConversionTests
{
    private static readonly double[][] Points = { new[] { 0.0, 0, 0 }, new[] { 3.0, 4, 1 }, new[] { 7.0, 3, -2 }, new[] { 10.0, 0, 5 } };
    private static readonly double[][] Tangents = { new[] { 1.0, 2, 0 }, new[] { 0.5, -1, 2 }, new[] { 2.0, 0, 0 }, new[] { -1.0, -1, 3 } };
    private static readonly double[] Parameters = { -1, 0.5, 4, 4.25 };

    private static ValueNode Point(double[] p) => ValueNode.FromObject("XYZ", new Dictionary<string, ValueNode>
    {
        ["X"] = ValueNode.FromDouble(p[0]), ["Y"] = ValueNode.FromDouble(p[1]), ["Z"] = ValueNode.FromDouble(p[2])
    });

    private static ValueNode Spline(int count = 4) => ValueNode.FromObject("Hermite", new Dictionary<string, ValueNode>
    {
        ["ControlPoints"] = ValueNode.FromList(Points.Take(count).Select(Point).ToList(), ordered: true),
        ["Tangents"] = ValueNode.FromList(Tangents.Take(count).Select(Point).ToList(), ordered: true),
        ["Parameters"] = ValueNode.FromList(Parameters.Take(count).Select(ValueNode.FromDouble).ToList(), ordered: true),
        ["IsBound"] = ValueNode.FromBool(true)
    });

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void The_b_spline_is_the_same_curve_at_the_same_parameters(int count)
    {
        var result = HermiteConversion.ToBSpline(Spline(count), "BSpline")!;

        result.TypeName.Should().Be("BSpline");
        result.Members!["IsBound"].AsBool.Should().BeTrue();
        ShouldFollow(result, Parameters.Take(count).ToArray(), Points, Tangents);
    }

    /// <summary>
    /// Revit refuses a double interior knot in a cubic. Its own splines have a continuous second
    /// derivative, which needs only single ones.
    /// </summary>
    [Fact]
    public void A_knot_is_single_where_the_second_derivative_is_continuous()
    {
        // Every point lies on x = t^3 - t, y = t^2, z = 2t; only the last piece leaves it.
        double[] t = { -1, 0.5, 4, 4.25 };
        var points = t.Select(v => new[] { v * v * v - v, v * v, 2 * v }).ToArray();
        var tangents = t.Select(v => new[] { 3 * v * v - 1, 2 * v, 2.0 }).ToArray();
        ValueNode Build() => ValueNode.FromObject("Hermite", new Dictionary<string, ValueNode>
        {
            ["ControlPoints"] = ValueNode.FromList(points.Select(Point).ToList(), ordered: true),
            ["Tangents"] = ValueNode.FromList(tangents.Select(Point).ToList(), ordered: true),
            ["Parameters"] = ValueNode.FromList(t.Select(ValueNode.FromDouble).ToList(), ordered: true)
        });

        Knots(HermiteConversion.ToBSpline(Build(), "BSpline")!).Should().Equal(-1, -1, -1, -1, 0.5, 4, 4.25, 4.25, 4.25, 4.25);
        ShouldFollow(HermiteConversion.ToBSpline(Build(), "BSpline")!, t, points, tangents);

        tangents[3][0] += 1;
        Knots(HermiteConversion.ToBSpline(Build(), "BSpline")!).Should().Equal(-1, -1, -1, -1, 0.5, 4, 4, 4.25, 4.25, 4.25, 4.25);
        ShouldFollow(HermiteConversion.ToBSpline(Build(), "BSpline")!, t, points, tangents);
    }

    [Fact]
    public void An_incomplete_record_has_no_conversion()
    {
        foreach (var missing in new[] { "ControlPoints", "Tangents", "Parameters" })
        {
            var spline = Spline();
            spline.Members!.Remove(missing);
            HermiteConversion.ToBSpline(spline, "BSpline").Should().BeNull();
        }

        var shorter = Spline();
        shorter.Members!["Tangents"].Items!.RemoveAt(0);
        HermiteConversion.ToBSpline(shorter, "BSpline").Should().BeNull();

        var flat = Spline();
        flat.Members!["Tangents"].Items![1].Members!.Remove("Z");
        HermiteConversion.ToBSpline(flat, "BSpline").Should().BeNull();

        var backwards = Spline();
        backwards.Members!["Parameters"].Items![2] = ValueNode.FromDouble(0.5);
        HermiteConversion.ToBSpline(backwards, "BSpline").Should().BeNull();
    }

    private static double[] Knots(ValueNode spline) => spline.Members!["Knots"].Items!.Select(k => k.AsDouble!.Value).ToArray();

    private static void ShouldFollow(ValueNode result, double[] parameters, double[][] points, double[][] tangents)
    {
        var knots = Knots(result);
        var control = result.Members!["CtrlPoints"].Items!
            .Select(p => new[] { "X", "Y", "Z" }.Select(a => p.Members![a].AsDouble!.Value).ToArray()).ToArray();
        knots.Length.Should().Be(control.Length + 4);
        result.Members["Weights"].Items!.Count.Should().Be(control.Length);

        for (var interval = 1; interval < parameters.Length; interval++)
        {
            for (var step = 0; step <= 10; step++)
            {
                var h = parameters[interval] - parameters[interval - 1];
                var t = parameters[interval - 1] + h * step / 10;
                for (var axis = 0; axis < 3; axis++)
                {
                    var expected = Hermite(h, step / 10.0, points[interval - 1][axis], tangents[interval - 1][axis], points[interval][axis], tangents[interval][axis]);
                    DeBoor(knots, control, t, axis).Should().BeApproximately(expected, 1e-11);
                }
            }
        }
    }

    private static double Hermite(double h, double s, double p0, double t0, double p1, double t1) =>
        (2 * s * s * s - 3 * s * s + 1) * p0 + (s * s * s - 2 * s * s + s) * h * t0 +
        (-2 * s * s * s + 3 * s * s) * p1 + (s * s * s - s * s) * h * t1;

    private static double DeBoor(double[] knots, double[][] control, double t, int axis)
    {
        var k = 3;
        while (k < control.Length - 1 && t >= knots[k + 1])
            k++;

        var d = Enumerable.Range(0, 4).Select(j => control[j + k - 3][axis]).ToArray();
        for (var r = 1; r <= 3; r++)
        {
            for (var j = 3; j >= r; j--)
            {
                var a = (t - knots[j + k - 3]) / (knots[j + 1 + k - r] - knots[j + k - 3]);
                d[j] = (1 - a) * d[j - 1] + a * d[j];
            }
        }

        return d[3];
    }
}
