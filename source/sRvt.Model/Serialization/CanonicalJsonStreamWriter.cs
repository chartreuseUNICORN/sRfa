using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace sRvt.Serialization;

/// <summary>
/// Writes exactly the bytes of <see cref="CanonicalJson.Serialize{T}"/> to a stream, or those without
/// the indentation, without building the whole document as a node tree or as one string.
/// </summary>
/// <remarks>
/// <para>
/// <b>Entry by entry where it is provably the same, whole document otherwise.</b> When the root is
/// a plain object, its properties are written in key order, and a <c>Dictionary&lt;string, V&gt;</c>
/// property (a capture's <c>nodes</c> and <c>geometry</c>) is written one entry at a time, so
/// memory follows the largest entry rather than the file. Each value goes through
/// <see cref="JsonSerializer"/> with the canonical options; only the sorting and the final text are
/// done here. A root this class cannot take apart safely — a struct, a map, a custom converter, an
/// attribute that changes how a property is written, a property declared as <c>object</c> or as a
/// polymorphic type — is converted in one piece instead, which gives the same bytes and costs more
/// memory.
/// </para>
/// <para>
/// No <c>Span</c> or <c>Memory</c> here on purpose: on net48 inside Revit those types come from
/// whichever System.Memory loaded first.
/// </para>
/// </remarks>
internal static class CanonicalJsonStreamWriter
{
    /// <summary>System.Text.Json's default nesting limit, which <see cref="CanonicalJson.Serialize{T}"/> is subject to.</summary>
    private const int MaxDepth = 64;

    private const int FlushThreshold = 64 * 1024;

    private static JsonWriterOptions OutputOptions(bool indented) =>
        new JsonWriterOptions { Indented = indented }.WithRelaxedEscaping();

    // One per nesting level a value is converted at. A value converted on its own starts again at
    // depth 0, so its limit is reduced by the levels already open around it; a document is then
    // refused at the same total depth whichever way it is written.
    private static readonly JsonSerializerOptions RootOptions = OptionsAtDepth(0);
    private static readonly JsonSerializerOptions PropertyOptions = OptionsAtDepth(1);
    internal static readonly JsonSerializerOptions EntryOptions = OptionsAtDepth(2);

    /// <summary>A property of a map entry, such as the geometry of a node.</summary>
    internal static readonly JsonSerializerOptions EntryPropertyOptions = OptionsAtDepth(3);

    private static JsonSerializerOptions OptionsAtDepth(int depth) => new(CanonicalJson.Options.SerializeOptions)
    {
        // Intermediate text only: it is parsed again before it is written.
        WriteIndented = false,
        MaxDepth = MaxDepth - depth,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    public static void Write<T>(T value, Stream destination, bool indented) => Write(value, destination, indented, null);

    /// <param name="value">The document.</param>
    /// <param name="destination">Where it goes.</param>
    /// <param name="indented">Whether with white space.</param>
    /// <param name="supplied">
    /// Writers of the values of some properties, by their JSON name, used instead of converting what the
    /// property holds. That must not be null, or the property would be left out. Null for none.
    /// </param>
    internal static void Write<T>(T value, Stream destination, bool indented, IReadOnlyDictionary<string, Action<Utf8JsonWriter>>? supplied)
    {
        var output = new LfStream(destination);
        using (var writer = new Utf8JsonWriter(output, OutputOptions(indented)))
        {
            if (value is not null && SeparableProperties(typeof(T)) is { } properties)
                WriteProperties(writer, value, properties, supplied);
            else if (supplied is not null)
                throw new InvalidOperationException($"{typeof(T).FullName} cannot be written one property at a time.");
            else
                WriteWhole(writer, value);
        }

        output.WriteByte((byte)'\n');
        destination.Flush();
    }

    private static void WriteWhole<T>(Utf8JsonWriter writer, T value)
    {
        using var document = CaptureLimits.Serializing(() => JsonSerializer.SerializeToDocument(value, RootOptions));
        if (document.RootElement.ValueKind == JsonValueKind.Null)
            throw new JsonException("Serialization produced no JSON node.");

        WriteSorted(writer, document.RootElement);
    }

    /// <summary>
    /// The properties of <paramref name="type"/> in key order, or <c>null</c> when converting them
    /// one at a time might not match converting the object.
    /// </summary>
    private static List<JsonPropertyInfo>? SeparableProperties(Type type)
    {
        var info = RootOptions.GetTypeInfo(type);
        if (info.Kind != JsonTypeInfoKind.Object
            || type.IsValueType // Nullable<S> reports the properties of Nullable, not of S
            || info.PolymorphismOptions != null
            || info.NumberHandling != null
            || info.OnSerializing != null
            || info.OnSerialized != null)
        {
            return null;
        }

        foreach (var property in info.Properties)
        {
            if (property.Get is null
                || property.ShouldSerialize != null
                || property.CustomConverter != null
                || property.NumberHandling != null
                || property.IsExtensionData
                || DependsOnRuntimeType(property.PropertyType))
            {
                return null;
            }
        }

        return info.Properties.OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// True when the value's own type, not the declared one, decides how it is written.
    /// System.Text.Json 8 then omits the type discriminator of a property that follows another
    /// such property, so what is written depends on the neighbours and cannot be done one at a time.
    /// </summary>
    private static bool DependsOnRuntimeType(Type declaredType) =>
        declaredType == typeof(object) || RootOptions.GetTypeInfo(declaredType).PolymorphismOptions != null;

    private static void WriteProperties(Utf8JsonWriter writer, object root, List<JsonPropertyInfo> properties,
        IReadOnlyDictionary<string, Action<Utf8JsonWriter>>? supplied)
    {
        writer.WriteStartObject();
        foreach (var property in properties)
        {
            // Nulls are omitted as properties, but kept as map values and array items.
            if (property.Get!(root) is not { } value)
                continue;

            writer.WritePropertyName(property.Name);
            if (supplied is not null && supplied.TryGetValue(property.Name, out var write))
                write(writer);
            else if (SortedEntries(value, property.PropertyType) is { } entries)
                WriteEntries(writer, entries, property.PropertyType.GetGenericArguments()[1]);
            else
                WriteValue(writer, value, property.PropertyType, PropertyOptions);
        }

        writer.WriteEndObject();
    }

    /// <summary>The entries of a plain string-keyed dictionary in key order, or <c>null</c> for anything else.</summary>
    private static List<DictionaryEntry>? SortedEntries(object value, Type declaredType)
    {
        if (!declaredType.IsGenericType
            || declaredType.GetGenericTypeDefinition() != typeof(Dictionary<,>)
            || declaredType.GetGenericArguments()[0] != typeof(string)
            || DependsOnRuntimeType(declaredType.GetGenericArguments()[1])
            || value.GetType() != declaredType
            || PropertyOptions.GetTypeInfo(declaredType).Kind != JsonTypeInfoKind.Dictionary)
        {
            return null;
        }

        var map = (IDictionary)value;
        var entries = new List<DictionaryEntry>(map.Count);
        foreach (DictionaryEntry entry in map)
        {
            // JSON text cannot hold a lone surrogate: the key changes as it is written, which can
            // change its order or make it repeat another. Left to the whole-value path, which
            // sorts the keys as written.
            if (HasLoneSurrogate((string)entry.Key))
                return null;

            entries.Add(entry);
        }

        entries.Sort((a, b) => string.CompareOrdinal((string)a.Key, (string)b.Key));
        return entries;
    }

    internal static bool HasLoneSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i]))
                continue;
            if (!char.IsSurrogatePair(text, i))
                return true;
            i++;
        }

        return false;
    }

    private static void WriteEntries(Utf8JsonWriter writer, List<DictionaryEntry> entries, Type valueType)
    {
        writer.WriteStartObject();
        foreach (var entry in entries)
        {
            writer.WritePropertyName((string)entry.Key);
            WriteValue(writer, entry.Value, valueType, EntryOptions);
        }

        writer.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value, Type declaredType, JsonSerializerOptions options)
    {
        using var document = CaptureLimits.Serializing(() => JsonSerializer.SerializeToDocument(value, declaredType, options));
        WriteSorted(writer, document.RootElement);
    }

    /// <summary>Copy an element, ordering every object's properties as <see cref="CanonicalJson"/> does. Array order is kept.</summary>
    internal static void WriteSorted(Utf8JsonWriter writer, JsonElement element) => WriteSorted(writer, element, null, default);

    /// <summary>
    /// As the other overload, with one more property in the outermost object, which must be one: what
    /// converting the object with that property set would give. Null <paramref name="extraName"/> for none.
    /// </summary>
    internal static void WriteSorted(Utf8JsonWriter writer, JsonElement element, string? extraName, JsonElement extraValue)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var properties = new List<KeyValuePair<string, JsonElement>>();
                foreach (var property in element.EnumerateObject())
                    properties.Add(new KeyValuePair<string, JsonElement>(property.Name, property.Value));
                if (extraName is not null)
                    properties.Add(new KeyValuePair<string, JsonElement>(extraName, extraValue));
                properties.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

                writer.WriteStartObject();
                for (var i = 0; i < properties.Count; i++)
                {
                    var key = properties[i].Key;
                    if (i > 0 && key == properties[i - 1].Key)
                        throw new ArgumentException($"An item with the same key has already been added. Key: {key}");

                    writer.WritePropertyName(key);
                    WriteSorted(writer, properties[i].Value);
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array when extraName is null:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                    WriteSorted(writer, item);
                writer.WriteEndArray();
                break;

            default:
                if (extraName is not null)
                    throw new InvalidOperationException("Only an object can be given another property.");
                element.WriteTo(writer);
                break;
        }

        if (writer.BytesPending >= FlushThreshold)
            writer.Flush();
    }

    /// <summary>
    /// Drops every CR. <see cref="Utf8JsonWriter"/> breaks lines with the platform's newline, and
    /// that is the only place a raw CR can come from: inside a JSON string it is always escaped.
    /// </summary>
    private sealed class LfStream(Stream destination) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            var end = offset + count;
            while (offset < end)
            {
                var cr = Array.IndexOf(buffer, (byte)'\r', offset, end - offset);
                var stop = cr < 0 ? end : cr;
                if (stop > offset)
                    destination.Write(buffer, offset, stop - offset);
                offset = stop + 1;
            }
        }

        /// <summary>Nothing to do: a flush for every block would only cut the compressed form into pieces.</summary>
        public override void Flush() { }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
