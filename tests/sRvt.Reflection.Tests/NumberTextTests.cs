using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using sRvt.Reflection.Walker;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

/// <summary>
/// A double has one text, whichever runtime writes it. Here and not in sRvt.Model.Tests because
/// this project runs on both.
/// </summary>
public class NumberTextTests
{
    private static readonly Regex Shape = new(@"\A-?(\d+)(?:\.(\d*[1-9]))?(?:E([+-]\d{2,3}))?\n\z", RegexOptions.CultureInvariant);

    private static string Written(double value) => CanonicalJson.Serialize(value);

    private static double FromBits(ulong bits) => BitConverter.Int64BitsToDouble(unchecked((long)bits));

    private static string Name(double value) => BitConverter.DoubleToInt64Bits(value).ToString("X16", CultureInfo.InvariantCulture);

    // Bits, not literals, and text worked out with exact arithmetic outside .NET: neither side of
    // the comparison may depend on how the host reads or prints a number.
    [Theory]
    // Exact ties at the 17th digit, rounded away from zero.
    [InlineData(0x40075B3400000000, "2.9195327758789063")]
    [InlineData(0xC0075B3400000000, "-2.9195327758789063")]
    [InlineData(0xC2546AA8D4151900, "-350755180628.39063")]
    // Zero, and integers.
    [InlineData(0x0000000000000000, "0")]
    [InlineData(0x8000000000000000, "0")]
    [InlineData(0x3FF0000000000000, "1")]
    [InlineData(0xC059000000000000, "-100")]
    [InlineData(0x433FFFFFFFFFFFFF, "9007199254740991")]
    // Ordinary fractions.
    [InlineData(0x3FB999999999999A, "0.10000000000000001")]
    [InlineData(0x3FEFFFFFFFFFFFFF, "0.99999999999999989")]
    [InlineData(0x400921FB54442D18, "3.1415926535897931")]
    // Where exponents begin: 1E-4 and 1E-5, 1E16 and 1E17.
    [InlineData(0x3F1A36E2EB1C432D, "0.0001")]
    [InlineData(0x3EE4F8B588E368F1, "1.0000000000000001E-05")]
    [InlineData(0x4341C37937E08000, "10000000000000000")]
    [InlineData(0x4376345785D8A000, "1E+17")]
    [InlineData(0x54B249AD2594C37D, "1E+100")]
    // The ends of the range: the largest, the smallest normal and the largest and smallest subnormals.
    [InlineData(0x7FEFFFFFFFFFFFFF, "1.7976931348623157E+308")]
    [InlineData(0x0010000000000000, "2.2250738585072014E-308")]
    [InlineData(0x000FFFFFFFFFFFFF, "2.2250738585072009E-308")]
    [InlineData(0x0000000000000001, "4.9406564584124654E-324")]
    public void Text_of_a_bit_pattern_is_fixed(ulong bits, string expected) =>
        Written(FromBits(bits)).Should().Be(expected + "\n");

    [Fact]
    public void Random_numbers_are_the_nearest_17_digits_and_read_back() =>
        CheckAll(RandomBits(50_000).Concat(Moderate(50_000)));

    [Fact]
    public void Ties_round_away_from_zero_and_read_back()
    {
        foreach (var tie in Ties(20_000))
        {
            if (!CheckExact(tie)) throw new Xunit.Sdk.XunitException($"{Name(tie)} was made to be a tie");
        }
    }

    [Fact]
    public void Numbers_beside_a_power_of_ten_are_the_nearest_17_digits()
    {
        var values = new List<double>();
        for (var power = -323; power <= 308; power++)
        {
            var bits = BitConverter.DoubleToInt64Bits(double.Parse("1E" + power.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
            for (var step = -3; step <= 3; step++)
                values.Add(BitConverter.Int64BitsToDouble(Math.Max(1, bits + step)));
        }

        CheckAll(values);
    }

    /// <summary>The layout is G17's on both runtimes, and so are the digits, except for how net8 rounds a tie.</summary>
    [Fact]
    public void Text_is_G17_except_at_ties()
    {
        foreach (var value in RandomBits(50_000).Concat(Moderate(50_000)))
        {
            var g17 = value.ToString("G17", CultureInfo.InvariantCulture) + "\n";
            if (Written(value) != g17 && !CheckExact(value))
                throw new Xunit.Sdk.XunitException($"{Name(value)} is {Written(value)} and not {g17}");
        }
    }

    [Fact]
    public void A_number_used_as_a_key_has_the_same_text()
    {
        var json = CanonicalJson.Serialize(new ObjectWalker().Walk(new Keyed()));

        json.Should().Contain("\"2.9195327758789063\":").And.NotContain("2.9195327758789062");
    }

    public sealed class Keyed
    {
        public Dictionary<double, int> Map { get; } = new() { [FromBits(0x40075B3400000000)] = 1 };
    }

    private static void CheckAll(IEnumerable<double> values)
    {
        foreach (var value in values)
            CheckExact(value);
    }

    /// <summary>
    /// Compares the text, as an exact fraction, with the value of the bits. Returns whether the
    /// value is a tie.
    /// </summary>
    private static bool CheckExact(double value)
    {
        var text = Written(value);
        var match = Shape.Match(text);
        if (!match.Success || (text[0] == '-') != (value < 0))
            throw new Xunit.Sdk.XunitException($"{Name(value)} has the malformed text {text}");

        var fraction = match.Groups[2].Value;
        var digits = (match.Groups[1].Value + fraction).TrimStart('0');
        var power = (match.Groups[3].Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : 0)
                    - fraction.Length - (17 - digits.Length);
        var written = BigInteger.Parse(digits.PadRight(17, '0'), CultureInfo.InvariantCulture);

        // Both sides times 2^1074 * 10^400, which makes them whole.
        var bits = BitConverter.DoubleToInt64Bits(value) & long.MaxValue;
        var exponent = (int)(bits >> 52);
        var mantissa = (bits & 0xFFFFFFFFFFFFFL) | (exponent == 0 ? 0 : 1L << 52);
        var exact = (new BigInteger(mantissa) << (Math.Max(exponent, 1) - 1)) * BigInteger.Pow(10, 400);
        var unit = BigInteger.Pow(10, 400 + power) << 1074;

        var error = 2 * (written * unit - exact);
        if (digits.Length > 17 || BigInteger.Abs(error) > unit || error == -unit)
            throw new Xunit.Sdk.XunitException($"{Name(value)} is not {text}");

        if (BitConverter.DoubleToInt64Bits(CanonicalJson.Deserialize<double>(text)) != BitConverter.DoubleToInt64Bits(value))
            throw new Xunit.Sdk.XunitException($"{Name(value)} does not read back from {text}");

        return error == unit;
    }

    private static IEnumerable<double> RandomBits(int count)
    {
        var random = new Random(29);
        var bytes = new byte[8];
        while (count > 0)
        {
            random.NextBytes(bytes);
            var value = BitConverter.ToDouble(bytes, 0);
            if (double.IsNaN(value) || double.IsInfinity(value) || value == 0) continue;

            count--;
            yield return value;
        }
    }

    /// <summary>The sizes a model holds.</summary>
    private static IEnumerable<double> Moderate(int count)
    {
        var random = new Random(30);
        for (var i = 0; i < count; i++)
            yield return (random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-8, 20));
    }

    /// <summary>An odd number over 2^(17-e), between 10^e and 10^(e+1), has exactly one digit too many, a 5.</summary>
    private static IEnumerable<double> Ties(int count)
    {
        var random = new Random(31);
        while (count > 0)
        {
            var e = random.Next(-7, 16);
            var scale = Math.Pow(2, 17 - e);
            var low = Math.Pow(10, e);
            var odd = Math.Floor(low * (1 + 9 * random.NextDouble()) * scale / 2) * 2 + 1;
            var value = odd / scale;
            if (odd >= 9007199254740992 || value <= low || value >= low * 10) continue;

            count--;
            yield return random.Next(2) == 0 ? value : -value;
        }
    }
}
