// Revit-free: compiled into tests/sRvt.Reflection.Tests as well.
using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt.Geometry;

/// <summary>
/// The exact cubic B-spline of a recorded cubic Hermite spline, over recorded members only.
/// </summary>
/// <remarks>
/// Pieces that share an end and its derivative need a double knot there. Where their second
/// derivatives agree as well, a single one is enough, and Revit refuses more in a cubic ("at most
/// degree - 2"). Its own splines agree everywhere. Each control point is the blossom (polar form) of
/// any piece it acts on, at the three knots that follow its first. The curve and its
/// parameterisation are unchanged.
/// </remarks>
internal static class HermiteConversion
{
    /// <summary>In feet: how far a single knot may move a control point where a double one is exact.</summary>
    private const double Tolerance = 1e-9;

    private static readonly string[] Axes = { "X", "Y", "Z" };

    /// <summary>Returns null when the record is not a complete Hermite spline.</summary>
    /// <param name="spline">Members <c>ControlPoints</c>, <c>Tangents</c> (derivatives by parameter) and <c>Parameters</c>.</param>
    /// <param name="targetType">The type name of the result: a B-spline with <c>Degree</c>, <c>Knots</c>, <c>CtrlPoints</c> and <c>Weights</c>.</param>
    public static ValueNode? ToBSpline(ValueNode spline, string targetType)
    {
        var members = spline.Members!;
        if (Items(members, "ControlPoints") is not { } points || Items(members, "Tangents") is not { } tangents ||
            Items(members, "Parameters") is not { } parameters ||
            points.Count < 2 || tangents.Count != points.Count || parameters.Count != points.Count ||
            !points.Concat(tangents).All(IsPoint))
            return null;

        var t = parameters.Select(p => p.AsDouble ?? double.NaN).ToArray();
        for (var i = 1; i < t.Length; i++)
        {
            if (!(t[i] > t[i - 1]))
                return null;
        }

        // Per axis and piece, the Bezier points of the cubic.
        var pieces = Axes.Select(axis => Enumerable.Range(1, t.Length - 1).Select(i =>
        {
            double p0 = Coordinate(points[i - 1], axis), p1 = Coordinate(points[i], axis), third = (t[i] - t[i - 1]) / 3;
            return new[] { p0, p0 + Coordinate(tangents[i - 1], axis) * third, p1 - Coordinate(tangents[i], axis) * third, p1 };
        }).ToArray()).ToArray();

        var knots = new List<double> { t[0], t[0], t[0], t[0] };
        for (var i = 1; i < t.Length - 1; i++)
        {
            knots.Add(t[i]);
            // With a single knot, both pieces give the control point between their inner ones.
            if (!pieces.All(axis => Math.Abs(Blossom(axis, i - 1, t[i - 1], t[i], t[i + 1]) - Blossom(axis, i, t[i - 1], t[i], t[i + 1])) <= Tolerance))
                knots.Add(t[i]);
        }

        knots.AddRange(Enumerable.Repeat(t[t.Length - 1], 4));

        var control = new List<ValueNode>();
        for (var i = 0; i < knots.Count - 4; i++)
        {
            // The piece on the first interval at or after the middle knot that lies in the point's reach.
            var piece = Math.Min(Array.IndexOf(t, knots[i + 2]), t.Length - 2);
            control.Add(ValueNode.FromObject(points[0].TypeName!, Axes
                .Select((axis, a) => (axis, Value: Blossom(pieces[a], piece, knots[i + 1], knots[i + 2], knots[i + 3])))
                .ToDictionary(c => c.axis, c => ValueNode.FromDouble(c.Value), StringComparer.Ordinal)));
        }

        var result = new Dictionary<string, ValueNode>(StringComparer.Ordinal)
        {
            ["Degree"] = ValueNode.FromInteger(3),
            ["Knots"] = Numbers(knots),
            ["CtrlPoints"] = ValueNode.FromList(control, ordered: true),
            ["Weights"] = Numbers(control.Select(_ => 1.0))
        };

        // What a curve of any type records about its extent.
        foreach (var name in new[] { "GetEndPoint", "GetEndParameter", "IsBound" })
        {
            if (members.TryGetValue(name, out var value))
                result[name] = value;
        }

        return ValueNode.FromObject(targetType, result);

        double Blossom(double[][] axis, int piece, double u, double v, double w)
        {
            var b = (double[])axis[piece].Clone();
            foreach (var at in new[] { u, v, w })
            {
                var s = (at - t[piece]) / (t[piece + 1] - t[piece]);
                b = b.Skip(1).Select((next, i) => (1 - s) * b[i] + s * next).ToArray();
            }

            return b[0];
        }
    }

    private static List<ValueNode>? Items(Dictionary<string, ValueNode> members, string name) =>
        members.TryGetValue(name, out var node) ? node.Items : null;

    private static bool IsPoint(ValueNode node) =>
        node?.TypeName is not null && node.Members is { } members &&
        Axes.All(axis => members.TryGetValue(axis, out var value) && value?.AsDouble is not null);

    private static ValueNode Numbers(IEnumerable<double> values) =>
        ValueNode.FromList(values.Select(ValueNode.FromDouble).ToList(), ordered: true);

    private static double Coordinate(ValueNode point, string axis) => point.Members![axis].AsDouble!.Value;
}
