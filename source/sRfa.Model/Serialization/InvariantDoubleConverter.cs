using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace sRfa.Serialization;

/// <summary>Writes doubles as invariant-culture "G17" so the text round-trips to the identical bit pattern regardless of locale.</summary>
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

/// <summary>The non-nullable counterpart of <see cref="InvariantDoubleConverter"/>.</summary>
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
