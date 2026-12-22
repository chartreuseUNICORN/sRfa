using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;

namespace sRvt;

/// <summary>
/// The text geometry is ordered and hashed by: every number rounded to 1e-9, members in ordinal
/// order, each value marked with its kind.
/// </summary>
/// <remarks>Changing anything here changes every shape and placement hash ever written.</remarks>
internal sealed class GeometryText
{
    /// <summary>What hashes are taken over.</summary>
    internal static readonly GeometryText Exact = new GeometryText(Number);

    private readonly Func<double, string> _number;

    /// <param name="number">How a number reads. Anything but <see cref="Number"/> is for comparing, never for hashing.</param>
    internal GeometryText(Func<double, string> number) => _number = number;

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
        if (shift <= -FastShift)
            return Small((ulong)mantissa, -shift, negative: bits < 0);

        var units = mantissa * UnitsPerOne;
        if (shift >= 0)
            units <<= shift;
        else
            units = (units + (BigInteger.One << (-shift - 1))) >> -shift;

        return (bits < 0 ? -units : units).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The smallest right shift <see cref="Small"/> takes: the units then fit a long.</summary>
    private const int FastShift = 20;

    /// <summary>
    /// What <see cref="Number"/> computes with <see cref="BigInteger"/>, in two 64-bit halves:
    /// <c>(mantissa * 10^9 + 2^(shift-1)) &gt;&gt; shift</c>. The same integer, so the same text, at a
    /// fraction of the cost. Every coordinate under about 8.6e9 takes this way.
    /// </summary>
    /// <param name="mantissa">Below 2^53, so the product is below 2^83.</param>
    /// <param name="shift">At least <see cref="FastShift"/>, so the result is below 2^63.</param>
    private static string Small(ulong mantissa, int shift, bool negative)
    {
        // Below 2^83 + 2^(shift-1) < 2^shift: rounds to zero.
        if (shift >= 84)
            return "0";

        // The product, as high * 2^64 + low.
        var lowProduct = (mantissa & 0xFFFFFFFFUL) * 1_000_000_000UL; // below 2^62
        var highProduct = (mantissa >> 32) * 1_000_000_000UL; // below 2^51
        var low = lowProduct + (highProduct << 32);
        var high = (highProduct >> 32) + (low < lowProduct ? 1UL : 0UL);

        // Half a unit of the result, for rounding half away from zero (the magnitude is rounded up).
        var half = shift - 1;
        if (half < 64)
        {
            var sum = low + (1UL << half);
            if (sum < low)
                high++;
            low = sum;
        }
        else
        {
            high += 1UL << (half - 64);
        }

        var units = shift < 64 ? (low >> shift) | (high << (64 - shift)) : high >> (shift - 64);
        if (units == 0)
            return "0";

        var signed = (long)units;
        return (negative ? -signed : signed).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The text of a primitive: type, then members.</summary>
    /// <param name="where">What to call the primitive in an error.</param>
    /// <exception cref="ArgumentException">
    /// It has no type, or a value that is missing or lacks what its kind needs. The message names the value.
    /// </exception>
    internal string Primitive(PrimitiveDef primitive, string where)
    {
        if (string.IsNullOrEmpty(primitive.Type)) throw new ArgumentException($"{where} has no type.");

        var text = new StringBuilder();
        Quote(text, primitive.Type!);
        var place = new Place(where);
        place.Push(".members");
        Append(text, primitive.Members, place);
        return text.ToString();
    }

    internal string Transform(TransformDef transform)
    {
        var text = new StringBuilder("T");
        Slot(text, "origin", transform.Origin);
        Slot(text, "x", transform.BasisX);
        Slot(text, "y", transform.BasisY);
        Slot(text, "z", transform.BasisZ);
        if (transform.Scale is { } scale)
            text.Append(" scale=").Append(_number(scale));
        return text.ToString();
    }

    internal string Point(PointDef point) =>
        _number(point.X) + "," + _number(point.Y) + "," + _number(point.Z);

    private void Slot(StringBuilder text, string name, PointDef? value)
    {
        if (value is not null)
            text.Append(' ').Append(name).Append('=').Append(Point(value));
    }

    /// <param name="where">Where the value is, written out only for an error.</param>
    private void Append(StringBuilder text, ValueNode? value, Place where)
    {
        if (value is null) throw new ArgumentException($"{where} is null.");

        switch (value.Kind)
        {
            case ValueKinds.Double:
                // A non-finite double is held as the very text Number gives it.
                text.Append(value.AsDouble is { } number ? _number(number) : Needed(value.AsString, value, where));
                break;
            case ValueKinds.Int:
                text.Append('i').Append((value.AsInteger ?? throw Missing(value, where)).ToString(CultureInfo.InvariantCulture));
                break;
            case ValueKinds.Bool:
                text.Append((value.AsBool ?? throw Missing(value, where)) ? "b1" : "b0");
                break;
            case ValueKinds.String:
                Quote(text, Needed(value.AsString, value, where));
                break;
            case ValueKinds.Enum:
                Quote(text.Append('e'), Needed(value.AsString, value, where));
                break;
            case ValueKinds.TypeId:
                Quote(text.Append('t'), Needed(value.AsString, value, where));
                break;
            case ValueKinds.Ref:
                Quote(text.Append('r'), Needed(value.Ref, value, where));
                break;
            case ValueKinds.Geometry:
                Quote(text.Append('g'), Needed(value.Ref, value, where));
                break;
            case ValueKinds.Object:
                Quote(text.Append('o'), Needed(value.TypeName, value, where));
                where.Push(".members");
                Append(text, value.Members, where);
                where.Pop();
                break;
            case ValueKinds.Map:
                where.Push(".entries");
                Append(text.Append('m'), value.Entries, where);
                where.Pop();
                break;
            case ValueKinds.List:
                if (value.Items is null) throw Missing(value, where);
                text.Append(value.Ordered == false ? "u[" : "[");
                for (var i = 0; i < value.Items.Count; i++)
                {
                    where.Push(".items[", index: i, end: "]");
                    Append(text, value.Items[i], where);
                    where.Pop();
                    text.Append(',');
                }

                text.Append(']');
                break;
            case ValueKinds.Error:
                Quote(text.Append('!'), Needed(value.TypeName, value, where));
                break;
            case ValueKinds.Denied:
                Quote(text.Append('d'), Needed(value.Reason, value, where));
                break;
            case ValueKinds.Truncated:
                Quote(text.Append('c'), Needed(value.Reason, value, where));
                text.Append((value.Count ?? 0).ToString(CultureInfo.InvariantCulture));
                break;
            case ValueKinds.Null:
                text.Append('n');
                break;
            default:
                throw new ArgumentException($"{where} has unknown kind '{value.Kind}'.");
        }
    }

    private void Append(StringBuilder text, Dictionary<string, ValueNode>? values, Place where)
    {
        if (values is null) throw new ArgumentException($"{where} is null.");

        text.Append('{');
        var names = new string[values.Count];
        values.Keys.CopyTo(names, 0);
        Array.Sort(names, StringComparer.Ordinal);
        foreach (var name in names)
        {
            Quote(text, name);
            where.Push("['", name, end: "']");
            Append(text.Append(':'), values[name], where);
            where.Pop();
            text.Append(',');
        }

        text.Append('}');
    }

    /// <summary>Quoted, with quotes, backslashes and line breaks escaped, so no string can imitate the text around it.</summary>
    private static void Quote(StringBuilder text, string value) =>
        text.Append('"')
            .Append(value.IndexOfAny(Escaped) < 0 ? value : value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n"))
            .Append('"');

    private static readonly char[] Escaped = { '\\', '"', '\n' };

    private static string Needed(string? text, ValueNode value, Place where) => text ?? throw Missing(value, where);

    private static ArgumentException Missing(ValueNode value, Place where) =>
        new ArgumentException($"{where} has kind '{value.Kind}' but no value.");

    /// <summary>
    /// Where a value is, kept as steps and written out only for an error: a spline's text would
    /// otherwise build a name for every number in it.
    /// </summary>
    private sealed class Place(string start)
    {
        private readonly List<(string Text, string Name, int Index, string End)> _steps = new();

        /// <param name="text">Written first.</param>
        /// <param name="name">Written next.</param>
        /// <param name="index">Written next when not negative.</param>
        /// <param name="end">Written last.</param>
        public void Push(string text, string name = "", int index = -1, string end = "") => _steps.Add((text, name, index, end));

        public void Pop() => _steps.RemoveAt(_steps.Count - 1);

        public override string ToString()
        {
            var text = new StringBuilder(start);
            foreach (var (step, name, index, end) in _steps)
            {
                text.Append(step).Append(name);
                if (index >= 0)
                    text.Append(index.ToString(CultureInfo.InvariantCulture));
                text.Append(end);
            }

            return text.ToString();
        }
    }
}
