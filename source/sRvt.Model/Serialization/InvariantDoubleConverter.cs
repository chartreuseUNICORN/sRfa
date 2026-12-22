using System;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace sRvt.Serialization;

/// <summary>
/// Writes doubles as invariant-culture "G17" so the text round-trips to the identical bit
/// pattern and never varies with the machine's locale. Ported from FamilyForge.Core's
/// <c>Manifest\InvariantDoubleConverter.cs</c>.
/// </summary>
/// <remarks>
/// <c>WriteRawValue</c> rather than <c>WriteNumberValue</c> is the point: the built-in writer
/// applies its own shortest-round-trippable formatting, which is not what the canonical format
/// specifies.
/// </remarks>
internal sealed class InvariantDoubleConverter : JsonConverter<double?>
{
    public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.TokenType == JsonTokenType.Null ? null : reader.GetDouble();
    }

    public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)
    {
        if (value == null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteRawValue(Number(value.Value));
    }

    /// <summary>
    /// <see cref="Text"/> of a finite value; a value that is not finite is refused in words, because JSON has no number
    /// for it, where <c>WriteRawValue</c> would throw a parser's message about text the caller never wrote.
    /// </summary>
    /// <exception cref="JsonException">The value is NaN or an infinity.</exception>
    internal static string Number(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new JsonException(
                $"A double that is not finite ({Text(value)}) has no JSON number, so it is not written. A capture holds one as the string \"NaN\", \"Infinity\" or \"-Infinity\": in a value, as ValueNode.FromDouble makes it (kind double, asString); in geometry, in its own field (docs/FORMAT.md, \"Numbers that are not finite\").");
        }

        return Text(value);
    }

    private static readonly BigInteger[] PowersOfTen = MakePowersOfTen();

    /// <summary>
    /// The G17 text, the same on every runtime: 17 significant digits, the exact value rounded to
    /// nearest, a tie away from zero, and <c>-0.0</c> written as <c>0</c>.
    /// </summary>
    /// <remarks>
    /// Integer arithmetic on the double's own bits, as in <see cref="GeometryText.Number"/>, and
    /// not <c>ToString("G17")</c>: net8 rounds a tie to even and net48 away from zero, and net48
    /// prints -0.0 as "0" and net8 as "-0". So the same model would serialize to different bytes
    /// in Revit 2024 (net48) and Revit 2025 (net8). Ties are common in geometry, which has many
    /// exact binary fractions. They go net48's way because that keeps the files already written
    /// by Revit 2024 unchanged.
    /// </remarks>
    internal static string Text(double value)
    {
        if (value == 0) return "0";
        if (double.IsNaN(value)) return "NaN";
        if (double.IsInfinity(value)) return value > 0 ? "Infinity" : "-Infinity";

        var bits = BitConverter.DoubleToInt64Bits(value);
        var binary = (int)((bits >> 52) & 0x7FF);
        var mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (binary == 0)
            binary = 1; // subnormal: no implicit leading bit
        else
            mantissa |= 1L << 52;

        // |value| = mantissa * 2^(binary - 1075), exactly. The logarithm is only a first guess at
        // the decimal exponent; Scale's whole part shows whether it was right.
        var exponent = (int)Math.Floor(Math.Log10(Math.Abs(value)));
        var digits = Scale(mantissa, binary - 1075, 16 - exponent, out var roundUp);
        if (digits < 10_000_000_000_000_000 || digits >= 100_000_000_000_000_000)
        {
            exponent += digits < 10_000_000_000_000_000 ? -1 : 1;
            digits = Scale(mantissa, binary - 1075, 16 - exponent, out roundUp);
        }

        if (roundUp && ++digits == 100_000_000_000_000_000)
        {
            digits /= 10;
            exponent++;
        }

        return Layout(bits < 0, digits.ToString(CultureInfo.InvariantCulture).TrimEnd('0'), exponent);
    }

    /// <summary>The whole part of mantissa * 2^two * 10^ten, and whether the rest is a half or more.</summary>
    private static long Scale(long mantissa, int two, int ten, out bool roundUp)
    {
        BigInteger numerator = mantissa;
        var denominator = BigInteger.One;
        if (ten >= 0)
            numerator *= PowersOfTen[ten];
        else
            denominator = PowersOfTen[-ten];

        if (two >= 0)
            numerator <<= two;
        else
            denominator <<= -two;

        var whole = BigInteger.DivRem(numerator, denominator, out var rest);
        roundUp = rest << 1 >= denominator;
        return (long)whole;
    }

    /// <summary>Places the point where G17 does: an exponent below 1E-04 and from 1E+17.</summary>
    private static string Layout(bool negative, string digits, int exponent)
    {
        var sign = negative ? "-" : "";
        if (exponent is < -4 or >= 17)
        {
            return sign + digits.Substring(0, 1) + (digits.Length > 1 ? "." + digits.Substring(1) : "")
                   + (exponent < 0 ? "E-" : "E+") + Math.Abs(exponent).ToString("00", CultureInfo.InvariantCulture);
        }

        if (exponent < 0)
            return sign + "0." + new string('0', -exponent - 1) + digits;

        var whole = exponent + 1;
        return digits.Length <= whole
            ? sign + digits.PadRight(whole, '0')
            : sign + digits.Substring(0, whole) + "." + digits.Substring(whole);
    }

    /// <summary>Up to 10^340, which brings the smallest subnormal to 17 digits.</summary>
    private static BigInteger[] MakePowersOfTen()
    {
        var powers = new BigInteger[341];
        powers[0] = BigInteger.One;
        for (var i = 1; i < powers.Length; i++)
            powers[i] = powers[i - 1] * 10;
        return powers;
    }
}

/// <summary>
/// The non-nullable counterpart. <b>This has no equivalent in FamilyForge.Core and is a
/// deliberate addition.</b>
/// </summary>
/// <remarks>
/// The ported converter handles <c>double?</c> only. Every double in both legacy models happens
/// to be nullable, so the gap was invisible — but the first non-nullable <c>double</c> added to
/// the schema would silently bypass G17 formatting and take byte-identical capture with it.
/// Registering both closes that hole before it can open. <c>NonNullableDoubleIsAlsoInvariant</c>
/// in the serializer tests is the guard; the determinism goldens prove the addition changes
/// nothing for the existing manifests.
/// </remarks>
internal sealed class InvariantNonNullableDoubleConverter : JsonConverter<double>
{
    public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.GetDouble();
    }

    public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
    {
        writer.WriteRawValue(InvariantDoubleConverter.Number(value));
    }
}

/// <summary>
/// For capture geometry doubles (<see cref="GeometrySummary"/>, <see cref="PointDef"/>), applied
/// per property with <c>[JsonConverter]</c>: finite values exactly as
/// <see cref="InvariantNonNullableDoubleConverter"/> writes them, and NaN / ±infinity as the
/// strings <c>"NaN"</c>, <c>"Infinity"</c>, <c>"-Infinity"</c> — the spellings
/// <see cref="ValueNode.FromDouble"/> uses — instead of raw text JSON has no literal for.
/// </summary>
/// <remarks>
/// Per property, not registered globally, on purpose: the family format's behaviour for a
/// non-finite double (the writer refuses it) is left exactly as it was.
/// </remarks>
internal sealed class NonFiniteAsStringDoubleConverter : JsonConverter<double>
{
    public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ReadValue(ref reader);

    public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
        WriteValue(writer, value);

    internal static double ReadValue(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.String)
            return reader.GetDouble();

        return reader.GetString() switch
        {
            "NaN" => double.NaN,
            "Infinity" => double.PositiveInfinity,
            "-Infinity" => double.NegativeInfinity,
            var other => throw new JsonException(
                $"'{other}' is not a number; the only strings a geometry double may hold are NaN, Infinity and -Infinity.")
        };
    }

    internal static void WriteValue(Utf8JsonWriter writer, double value)
    {
        if (double.IsNaN(value))
            writer.WriteStringValue("NaN");
        else if (double.IsPositiveInfinity(value))
            writer.WriteStringValue("Infinity");
        else if (double.IsNegativeInfinity(value))
            writer.WriteStringValue("-Infinity");
        else
            writer.WriteRawValue(InvariantDoubleConverter.Text(value));
    }
}
