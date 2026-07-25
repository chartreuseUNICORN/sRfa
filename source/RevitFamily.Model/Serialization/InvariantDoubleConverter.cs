using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RevitFamily.Serialization;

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

        writer.WriteRawValue(value.Value.ToString("G17", CultureInfo.InvariantCulture));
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
        writer.WriteRawValue(value.ToString("G17", CultureInfo.InvariantCulture));
    }
}
