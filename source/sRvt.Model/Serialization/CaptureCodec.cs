using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace sRvt.Serialization;

/// <summary>
/// Whole project-capture documents between the expanded form (version 1, and what the model reads) and the version 2
/// encoding (docs/SCHEMA-V2-DESIGN.md). These hold the document as one tree; the writers that stream use the same
/// encoder and decoder an entry at a time.
/// </summary>
internal static class CaptureCodec
{
    /// <summary>The version this codec writes.</summary>
    public const int Version = 2;

    private static readonly JsonDocumentOptions ReadOptions = new() { MaxDepth = CanonicalJson.Options.DeserializeOptions.MaxDepth };

    internal static JsonWriterOptions WriterOptions => default(JsonWriterOptions).WithRelaxedEscaping();

    /// <summary>
    /// Version 2 text of a project capture of version 1 or 2, in <paramref name="layout"/>, ending in one LF.
    /// The declarations are derived again from the content, so equal content gives equal bytes.
    /// </summary>
    /// <exception cref="JsonException">Not a project capture of version 1 or 2, or content with no version 2 encoding.</exception>
    public static string Encode(string json, CaptureLayout layout)
    {
        using var output = new MemoryStream();
        Encode(json, output, layout);
        return new UTF8Encoding(false).GetString(output.ToArray());
    }

    /// <summary>As <see cref="Encode(string, CaptureLayout)"/>, to a stream, which is left open.</summary>
    public static void Encode(string json, Stream destination, CaptureLayout layout)
    {
        using var document = JsonDocument.Parse(json, ReadOptions);
        Encode(document.RootElement, destination, layout);
    }

    public static void Encode(JsonElement root, Stream destination, CaptureLayout layout)
    {
        var version = RequireProject(root);
        var expanded = version == 2 ? Expanded(root, problems: null) : null;
        try
        {
            EncodeExpanded(expanded?.RootElement ?? root, destination, layout);
        }
        finally
        {
            expanded?.Dispose();
        }
    }

    /// <summary>The expanded form of a version 2 document, without its declarations; <c>schemaVersion</c> as it is.</summary>
    /// <exception cref="JsonException">A value that cannot be decoded.</exception>
    public static string Decode(string json)
    {
        using var document = JsonDocument.Parse(json, ReadOptions);
        using var expanded = Expanded(document.RootElement, problems: null);
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, WriterOptions))
            CanonicalJsonStreamWriter.WriteSorted(writer, expanded.RootElement);
        return new UTF8Encoding(false).GetString(output.ToArray());
    }

    /// <summary>The expanded text of a version 2 document, its members in the order of the file; for an upgrade step.</summary>
    internal static string DecodeText(string json, bool lenient)
    {
        using var document = JsonDocument.Parse(json, ReadOptions);
        using var expanded = Expanded(document.RootElement, lenient ? new List<string>() : null);
        return expanded.RootElement.GetRawText();
    }

    /// <summary>
    /// The version of a project capture this library can encode, 1 or 2; anything else throws.
    /// </summary>
    internal static int RequireProject(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || Json.Get(root, "kind") is not { ValueKind: JsonValueKind.String } kind || kind.GetString() != DocumentKinds.Project)
        {
            throw new JsonException("This is not a project capture.");
        }

        if (Json.Get(root, "schemaVersion") is not { ValueKind: JsonValueKind.Number } version
            || !version.TryGetInt32(out var number) || number is < 1 or > Version)
        {
            throw new JsonException($"This project capture is schema {Json.Get(root, "schemaVersion").GetRawText()}; "
                                    + $"only v1 and v{Version} can be written as v{Version}.");
        }

        if (number == 1 && Json.Has(root, "declarations"))
            throw new JsonException("This v1 project capture has a 'declarations' member, which only v2 may have.");

        return number;
    }

    /// <summary>
    /// The document with every node and geometry entry decoded against its declarations, and the declarations left
    /// out. With <paramref name="problems"/>, faults are added to it and decoding goes on; without, they throw.
    /// </summary>
    internal static JsonDocument Expanded(JsonElement root, List<string>? problems, bool keepDeclarations = false)
    {
        var declarations = Json.Get(root, "declarations") is { ValueKind: not JsonValueKind.Undefined } found
            ? Declarations.Read(found, problems)
            : Declarations.Empty;
        var decoder = new DeclaredValueDecoder(declarations, problems);

        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, WriterOptions))
        {
            writer.WriteStartObject();
            foreach (var property in root.EnumerateObject())
            {
                if (property.Name == "declarations" && !keepDeclarations) continue;

                writer.WritePropertyName(property.Name);
                if (property.Name is "nodes" or "geometry" && property.Value.ValueKind == JsonValueKind.Object)
                {
                    var isNodes = property.Name == "nodes";
                    writer.WriteStartObject();
                    foreach (var entry in property.Value.EnumerateObject())
                    {
                        writer.WritePropertyName(entry.Name);
                        var where = $"{property.Name}['{entry.Name}']";
                        if (isNodes)
                            decoder.Node(writer, entry.Value, where);
                        else
                            decoder.Shape(writer, entry.Value, where);
                    }

                    writer.WriteEndObject();
                }
                else
                {
                    property.Value.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        output.Position = 0; // the Stream overload: the byte[] one needs System.Memory on .NET Framework

        return JsonDocument.Parse(output, ReadOptions);
    }

    /// <summary>Encodes an expanded document: derives its declarations, then writes it.</summary>
    internal static void EncodeExpanded(JsonElement root, Stream destination, CaptureLayout layout)
    {
        var builder = new DeclarationsBuilder();
        var nodes = Json.Get(root, "nodes");
        var geometry = Json.Get(root, "geometry");
        if (nodes.ValueKind == JsonValueKind.Object)
        {
            foreach (var node in nodes.EnumerateObject()) builder.ObserveNode(node.Value);
        }

        if (geometry.ValueKind == JsonValueKind.Object)
        {
            foreach (var shape in geometry.EnumerateObject()) builder.ObserveShape(shape.Value);
        }

        var encoder = new DeclaredValueEncoder(builder.Build());
        var properties = new List<JsonProperty>();
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name != "declarations") properties.Add(property);
        }

        WriteDocument(destination, layout, encoder.Declarations, properties, (writer, name, value) =>
        {
            if (name == "nodes" && value.ValueKind == JsonValueKind.Object)
            {
                writer.WriteStartObject();
                foreach (var node in Json.Sorted(value))
                {
                    writer.WritePropertyName(node.Name);
                    encoder.Node(writer, node.Value);
                }

                writer.WriteEndObject();
                return true;
            }

            if (name == "geometry" && value.ValueKind == JsonValueKind.Object)
            {
                writer.WriteStartObject();
                foreach (var shape in Json.Sorted(value))
                {
                    writer.WritePropertyName(shape.Name);
                    encoder.Shape(writer, shape.Value);
                }

                writer.WriteEndObject();
                return true;
            }

            return false;
        });
    }

    /// <summary>
    /// Writes the top level of a version 2 document in key order: <c>declarations</c>, <c>schemaVersion</c> <see cref="Version"/>, and
    /// the given members, each by <paramref name="write"/> or, when that returns false, sorted as it is.
    /// </summary>
    internal static void WriteDocument(Stream destination, CaptureLayout layout, Declarations declarations,
        IEnumerable<JsonProperty> members, Func<Utf8JsonWriter, string, JsonElement, bool> write)
    {
        var top = new List<KeyValuePair<string, JsonElement>>();
        foreach (var member in members)
        {
            if (member.Name is not ("declarations" or "schemaVersion"))
                top.Add(new KeyValuePair<string, JsonElement>(member.Name, member.Value));
        }

        top.Add(new KeyValuePair<string, JsonElement>("declarations", default));
        top.Add(new KeyValuePair<string, JsonElement>("schemaVersion", default));
        top.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

        var layoutStream = new JsonLayout(destination, layout);
        using (var writer = new Utf8JsonWriter(layoutStream, WriterOptions))
        {
            writer.WriteStartObject();
            for (var i = 0; i < top.Count; i++)
            {
                var name = top[i].Key;
                if (i > 0 && name == top[i - 1].Key)
                    throw new ArgumentException($"An item with the same key has already been added. Key: {name}");

                writer.WritePropertyName(name);
                if (name == "declarations")
                    declarations.WriteTo(writer);
                else if (name == "schemaVersion")
                    writer.WriteNumberValue(Version);
                else if (!write(writer, name, top[i].Value))
                    CanonicalJsonStreamWriter.WriteSorted(writer, top[i].Value);

                if (writer.BytesPending > 64 * 1024) writer.Flush();
            }

            writer.WriteEndObject();
        }

        layoutStream.End();
    }

    /// <summary>
    /// The model of a capture of version 2 or later, decoded: an entry at a time when the file is as this library
    /// writes one, otherwise as one tree. <c>SchemaVersion</c> is the file's.
    /// </summary>
    /// <param name="json">The capture.</param>
    /// <param name="lenient">
    /// Faults in the declarations and values are left out (a value becomes the null value) instead of thrown, for a
    /// validator that reports them itself.
    /// </param>
    /// <exception cref="JsonException">A fault, when not <paramref name="lenient"/>; or the text does not bind.</exception>
    public static DocumentCapture ReadModel(string json, bool lenient)
    {
        try
        {
            if (ReadModelByEntries(() => new StringUtf8Stream(json), lenient) is { } capture) return capture;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException
                                              or ArgumentException or FormatException or InvalidDataException)
        {
            // The whole text decides, and says what is wrong in its own words.
        }

        using var document = JsonDocument.Parse(json, ReadOptions);
        using var expanded = Expanded(document.RootElement, lenient ? new List<string>() : null);
        return expanded.RootElement.Deserialize<DocumentCapture>(CanonicalJson.Options.DeserializeOptions)
               ?? throw new JsonException("Deserialization returned null.");
    }

    private static DocumentCapture? ReadModelByEntries(Func<Stream> open, bool lenient)
    {
        var pass = new ModelPass(lenient);
        var envelope = CaptureEntryReader.Read(open, pass);
        if (envelope is null || envelope.Extra is { Count: > 0 }) return null;

        using var bytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(bytes))
        {
            writer.WriteStartObject();
            foreach (var pair in envelope.Small)
            {
                if (pair.Key == "declarations") continue;
                writer.WritePropertyName(pair.Key);
                pair.Value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        bytes.Position = 0; // the Stream overload: the byte[] one needs System.Memory on .NET Framework

        var capture = JsonSerializer.Deserialize<DocumentCapture>(bytes, CanonicalJson.Options.DeserializeOptions);
        if (capture is null) return null;
        if (envelope.Seen.Contains(CaptureEntryReader.NodesName)) capture.Nodes = pass.Nodes;
        if (envelope.Seen.Contains(CaptureEntryReader.GeometryName)) capture.Geometry = pass.Geometry;
        return capture;
    }

    /// <summary>Decodes and binds each entry; a repeated key gives up, since which copy wins is the whole text's to say.</summary>
    private sealed class ModelPass(bool lenient) : CaptureEntryPass
    {
        private readonly List<string>? _problems = lenient ? new List<string>() : null;

        protected override bool Lenient => lenient;

        public Dictionary<string, Node> Nodes { get; } = new();

        public Dictionary<string, GeometryBlob> Geometry { get; } = new();

        protected override void Node(string key, JsonElement element)
        {
            if (Nodes.ContainsKey(key))
            {
                GaveUp = true;
                return;
            }

            using var expanded = Expand(node: true, key, element, _problems);
            Nodes[key] = expanded.RootElement.Deserialize<Node>(CanonicalJson.Options.DeserializeOptions)!;
        }

        protected override void Shape(string key, JsonElement element)
        {
            if (Geometry.ContainsKey(key))
            {
                GaveUp = true;
                return;
            }

            using var expanded = Expand(node: false, key, element, _problems);
            Geometry[key] = expanded.RootElement.Deserialize<GeometryBlob>(CanonicalJson.Options.DeserializeOptions)!;
        }
    }
}
