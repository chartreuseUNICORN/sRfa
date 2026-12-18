using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace sRvt;

/// <summary>
/// The text geometry is ordered and hashed by: every number rounded to 1e-9, only the slots that
/// are set, each under its own name (so a slot added later does not disturb existing hashes).
/// </summary>
/// <remarks>Changing anything here changes every shape and placement hash ever written.</remarks>
internal static class GeometryText
{
    private static readonly BigInteger UnitsPerOne = new BigInteger(1_000_000_000);

    /// <summary>
    /// <paramref name="value"/> in whole units of 1e-9, rounded half away from zero, as decimal digits.
    /// </summary>
    /// <remarks>
    /// Integer arithmetic on the double's own bits, never <c>double.ToString</c> or <c>Math.Round</c>:
    /// those differ between net48 and net8 (shortest "R" text, G17's last digit, "-0"), and
    /// <c>Math.Round(v, 9)</c> scales in floating point, which is inexact for large values. Here
    /// the product is exact and the only formatting is of an integer, so both runtimes must agree.
    /// Negative zero, and anything that rounds to zero, is "0".
    /// </remarks>
    internal static string Number(double value)
    {
        if (double.IsNaN(value)) return "NaN";
        if (double.IsPositiveInfinity(value)) return "Infinity";
        if (double.IsNegativeInfinity(value)) return "-Infinity";

        var bits = BitConverter.DoubleToInt64Bits(value);
        var exponent = (int)((bits >> 52) & 0x7FF);
        var mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent == 0)
            exponent = 1; // subnormal: no implicit leading bit
        else
            mantissa |= 1L << 52;

        // |value| = mantissa * 2^(exponent - 1075), exactly.
        var shift = exponent - 1075;
        var units = mantissa * UnitsPerOne;
        if (shift >= 0)
            units <<= shift;
        else
            units = (units + (BigInteger.One << (-shift - 1))) >> -shift;

        return (bits < 0 ? -units : units).ToString(CultureInfo.InvariantCulture);
    }

    internal static string Curve(CurveDef curve)
    {
        var text = new StringBuilder();
        Append(text, curve);
        return text.ToString();
    }

    internal static string Surface(SurfaceDef surface)
    {
        var text = new StringBuilder();
        text.Append(surface.Kind);
        Slot(text, "origin", surface.Origin);
        Slot(text, "x", surface.BasisX);
        Slot(text, "y", surface.BasisY);
        Slot(text, "z", surface.BasisZ);
        Slot(text, "radius", surface.Radius);
        Slot(text, "halfAngle", surface.HalfAngle);
        Slot(text, "profile", surface.Profile);
        Slot(text, "rail1", surface.Rail1);
        Slot(text, "rail2", surface.Rail2);
        Slot(text, "railPoint1", surface.RailPoint1);
        Slot(text, "railPoint2", surface.RailPoint2);
        Slot(text, "countU", surface.CountU);
        Slot(text, "countV", surface.CountV);
        Slot(text, "points", surface.Points);
        Slot(text, "periodicU", surface.PeriodicU);
        Slot(text, "periodicV", surface.PeriodicV);
        Slot(text, "parametersU", surface.ParametersU);
        Slot(text, "parametersV", surface.ParametersV);
        Slot(text, "tangentsU", surface.TangentsU);
        Slot(text, "tangentsV", surface.TangentsV);
        Slot(text, "mixedDerivatives", surface.MixedDerivatives);
        Slot(text, "degreeU", surface.DegreeU);
        Slot(text, "degreeV", surface.DegreeV);
        Slot(text, "knotsU", surface.KnotsU);
        Slot(text, "knotsV", surface.KnotsV);
        Slot(text, "controlPoints", surface.ControlPoints);
        Slot(text, "weights", surface.Weights);
        Slot(text, "reverseOrientation", surface.ReverseOrientation);
        if (surface.Envelope is { } envelope)
        {
            text.Append(" envelope=").Append(Number(envelope.MinU)).Append(',').Append(Number(envelope.MinV))
                .Append(',').Append(Number(envelope.MaxU)).Append(',').Append(Number(envelope.MaxV));
        }

        return text.ToString();
    }

    internal static string Transform(TransformDef transform)
    {
        var text = new StringBuilder("T");
        Slot(text, "origin", transform.Origin);
        Slot(text, "x", transform.BasisX);
        Slot(text, "y", transform.BasisY);
        Slot(text, "z", transform.BasisZ);
        Slot(text, "scale", transform.Scale);
        return text.ToString();
    }

    internal static string Point(PointDef point) =>
        Number(point.X) + "," + Number(point.Y) + "," + Number(point.Z);

    private static void Append(StringBuilder text, CurveDef curve)
    {
        text.Append(curve.Kind);
        Slot(text, "points", curve.Points);
        Slot(text, "origin", curve.Origin);
        Slot(text, "x", curve.BasisX);
        Slot(text, "y", curve.BasisY);
        Slot(text, "z", curve.BasisZ);
        Slot(text, "radius", curve.Radius);
        Slot(text, "radiusY", curve.RadiusY);
        Slot(text, "start", curve.StartParameter);
        Slot(text, "end", curve.EndParameter);
        Slot(text, "pitch", curve.Pitch);
        Slot(text, "degree", curve.Degree);
        Slot(text, "knots", curve.Knots);
        Slot(text, "weights", curve.Weights);
        Slot(text, "tangents", curve.Tangents);
        Slot(text, "parameters", curve.Parameters);
        Slot(text, "periodic", curve.Periodic);
    }

    private static void Slot(StringBuilder text, string name, PointDef? value)
    {
        if (value is not null)
            text.Append(' ').Append(name).Append('=').Append(Point(value));
    }

    private static void Slot(StringBuilder text, string name, double? value)
    {
        if (value is not null)
            text.Append(' ').Append(name).Append('=').Append(Number(value.Value));
    }

    private static void Slot(StringBuilder text, string name, int? value)
    {
        if (value is not null)
            text.Append(' ').Append(name).Append('=').Append(value.Value.ToString(CultureInfo.InvariantCulture));
    }

    private static void Slot(StringBuilder text, string name, bool? value)
    {
        if (value is not null)
            text.Append(' ').Append(name).Append('=').Append(value.Value ? '1' : '0');
    }

    private static void Slot(StringBuilder text, string name, CurveDef? value)
    {
        if (value is null) return;

        text.Append(' ').Append(name).Append("=(");
        Append(text, value);
        text.Append(')');
    }

    private static void Slot(StringBuilder text, string name, List<PointDef>? values)
    {
        if (values is null) return;

        text.Append(' ').Append(name).Append("=[");
        foreach (var value in values)
            text.Append(Point(value)).Append(';');
        text.Append(']');
    }

    private static void Slot(StringBuilder text, string name, List<double>? values)
    {
        if (values is null) return;

        text.Append(' ').Append(name).Append("=[");
        foreach (var value in values)
            text.Append(Number(value)).Append(';');
        text.Append(']');
    }
}
