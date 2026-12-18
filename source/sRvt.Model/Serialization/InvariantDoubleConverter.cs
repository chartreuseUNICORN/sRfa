using System;
using System.Collections.Generic;
using System.Globalization;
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

        writer.WriteRawValue(Text(value.Value));
    }

    /// <summary>
    /// G17, invariant, with <c>-0.0</c> written as <c>0</c>. Not cosmetic: net48 formats -0.0 as
    /// "0" and net8 as "-0", so without the fold the same model serializes to different bytes in
    /// Revit 2024 (net48) and Revit 2025 (net8). The fold removes that one difference; it does not
    /// make the two runtimes agree everywhere. Known gap, not addressed: net48's G17 rounds some
    /// halfway cases differently in the last digit for large magnitudes (bits C2546AA8D4151900:
    /// net48 "-350755180628.39062", net8 "...063"), so such a value still serializes differently
    /// across Revit 2024 and 2025.
    /// </summary>
    internal static string Text(double value) =>
        (value == 0 ? 0.0 : value).ToString("G17", CultureInfo.InvariantCulture);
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
        writer.WriteRawValue(InvariantDoubleConverter.Text(value));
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

/// <summary>
/// <see cref="NonFiniteAsStringDoubleConverter"/> for each item of a list: a <c>[JsonConverter]</c>
/// on a list property replaces the list's converter, not its items'.
/// </summary>
internal sealed class NonFiniteAsStringDoubleListConverter : JsonConverter<List<double>>
{
    public override List<double> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("Expected an array of numbers.");

        var values = new List<double>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            values.Add(NonFiniteAsStringDoubleConverter.ReadValue(ref reader));
        return values;
    }

    public override void Write(Utf8JsonWriter writer, List<double> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in value)
            NonFiniteAsStringDoubleConverter.WriteValue(writer, item);
        writer.WriteEndArray();
    }
}
