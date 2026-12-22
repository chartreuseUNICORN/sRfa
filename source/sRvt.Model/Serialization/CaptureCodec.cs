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

    internal static JsonWriterOptions WriterOptions { get; } = default(JsonWriterOptions).WithRelaxedEscaping();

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
        CaptureLimits.Check(json);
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
        CaptureLimits.Check(json);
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
        // First, so that a capture whose only kind is in another case is refused for that, as by every other reader.
        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var member in root.EnumerateObject())
            {
                if (DocumentCaptureFile.TopLevelNameProblem(member.Name) is { } problem) throw new JsonException(problem);
            }
        }

        if (root.ValueKind != JsonValueKind.Object
            || Json.Get(root, "kind") is not { ValueKind: JsonValueKind.String } kind || kind.GetString() != DocumentKinds.Project)
        {
            throw new JsonException("This is not a project capture.");
        }

        if (Json.Get(root, "schemaVersion") is not { ValueKind: JsonValueKind.Number } version
            || !version.TryGetInt32(out var number) || number is < 1 or > Version)
        {
            // A missing schemaVersion is a default element, which has no text.
            var stated = Json.Get(root, "schemaVersion") is { ValueKind: not JsonValueKind.Undefined } given ? given.GetRawText() : "not stated";
            throw new JsonException($"This project capture is schema {stated}; only v1 and v{Version} can be written as v{Version}.");
        }

        if (number == 1 && Json.Has(root, "declarations"))
            throw new JsonException("This v1 project capture has a 'declarations' member, which only v2 may have.");
        if (number == 1 && Json.Has(root, TablesName))
            throw new JsonException($"This v1 project capture has a '{TablesName}' member, which only v2 may have.");

        return number;
    }

    /// <summary>The top-level member that holds a table of nodes for each class (docs/SCHEMA-V2-RELATIONAL.md).</summary>
    internal const string TablesName = "tables";

    /// <summary>
    /// The document with every node and geometry entry decoded against its declarations, and the declarations left
    /// out. The rows of <c>tables</c> join the nodes of <c>nodes</c>, each with its table's name as its <c>class</c>, in
    /// one <c>nodes</c> where the first of the two was. With <paramref name="problems"/>, faults are added to it and
    /// decoding goes on; without, they throw.
    /// </summary>
    /// <remarks>
    /// Faults of the tables (docs/SCHEMA-V2-RELATIONAL.md): a key in two places (the first stays), a row with a
    /// <c>class</c> of its own, and a table that is not an object. A node with a class in <c>nodes</c> is the long form,
    /// which stays valid; a writer puts it in its table.
    /// </remarks>
    internal static JsonDocument Expanded(JsonElement root, List<string>? problems, bool keepDeclarations = false)
    {
        var declarations = Json.Get(root, "declarations") is { ValueKind: not JsonValueKind.Undefined } found
            ? Declarations.Read(found, problems)
            : Declarations.Empty;
        var decoder = new DeclaredValueDecoder(declarations, problems);
        var nodesWritten = false;

        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, WriterOptions))
        {
            writer.WriteStartObject();
            foreach (var property in root.EnumerateObject())
            {
                if (property.Name == "declarations" && !keepDeclarations) continue;

                if (property.Name is "nodes" or TablesName)
                {
                    if (nodesWritten) continue;
                    nodesWritten = true;
                    writer.WritePropertyName("nodes");
                    Nodes(writer, Json.Get(root, "nodes"), Json.Get(root, TablesName), decoder, problems);
                    continue;
                }

                writer.WritePropertyName(property.Name);
                if (property.Name == "geometry" && property.Value.ValueKind == JsonValueKind.Object)
                {
                    writer.WriteStartObject();
                    foreach (var entry in property.Value.EnumerateObject())
                    {
                        writer.WritePropertyName(entry.Name);
                        decoder.Shape(writer, entry.Value, $"geometry['{entry.Name}']");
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

    /// <summary>The nodes of <c>nodes</c>, then the rows of <c>tables</c>, decoded into one map.</summary>
    private static void Nodes(Utf8JsonWriter writer, JsonElement nodes, JsonElement tables, DeclaredValueDecoder decoder, List<string>? problems)
    {
        if (nodes.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined) && tables.ValueKind == JsonValueKind.Undefined)
        {
            nodes.WriteTo(writer); // not a map: the model says so in its own words
            return;
        }

        var places = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.Ordinal);
        writer.WriteStartObject();
        if (nodes.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in nodes.EnumerateObject())
            {
                var where = $"nodes['{entry.Name}']";
                if (!Place(entry.Name, "\0nodes", where, places, problems)) continue;

                writer.WritePropertyName(entry.Name);
                decoder.Node(writer, entry.Value, where);
            }
        }
        else if (nodes.ValueKind != JsonValueKind.Undefined)
        {
            Fail(problems, $"nodes is {Json.KindName(nodes.ValueKind)}; it must be an object.");
        }

        if (tables.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var table in tables.EnumerateObject())
            {
                if (!names.Add(table.Name))
                    Fail(problems, $"duplicate key '{table.Name}' in $['{TablesName}'].");
                if (table.Value.ValueKind != JsonValueKind.Object)
                {
                    Fail(problems, $"{TablesName}['{table.Name}'] is {Json.KindName(table.Value.ValueKind)}; a table is an object of rows.");
                    continue;
                }

                foreach (var row in table.Value.EnumerateObject())
                {
                    var where = $"{TablesName}['{table.Name}']['{row.Name}']";
                    if (!Place(row.Name, table.Name, where, places, problems)) continue;

                    writer.WritePropertyName(row.Name);
                    decoder.Node(writer, row.Value, where, table.Name);
                }
            }
        }
        else if (tables.ValueKind != JsonValueKind.Undefined)
        {
            Fail(problems, $"{TablesName} is {Json.KindName(tables.ValueKind)}; it must be an object.");
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// Records where a node's key is; false, with the fault, when it is already in another map. A key repeated in one
    /// map is written twice, for the duplicate-key check to report as it does in version 1.
    /// </summary>
    private static bool Place(string key, string map, string where, Dictionary<string, KeyValuePair<string, string>> places, List<string>? problems)
    {
        if (places.TryGetValue(key, out var first))
        {
            if (first.Key == map) return true;
            Fail(problems, $"{where} has the key of {first.Value}; a key is in one place only.");
            return false;
        }

        places[key] = new KeyValuePair<string, string>(map, where);
        return true;
    }

    private static void Fail(List<string>? problems, string message)
    {
        if (problems is null) throw new JsonException(message);
        problems.Add(message);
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
        var properties = new List<KeyValuePair<string, JsonElement>>();
        List<KeyValuePair<string, JsonElement>>? classless = null;
        SortedDictionary<string, List<KeyValuePair<string, JsonElement>>>? tables = null;
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name == "declarations") continue;
            if (property.Name == "nodes" && property.Value.ValueKind == JsonValueKind.Object)
            {
                using (var sorted = SortedProperties.Of(property.Value))
                    Group(sorted, out classless, out tables);
                properties.Add(new KeyValuePair<string, JsonElement>(TablesName, default));
                if (classless.Count > 0) properties.Add(new KeyValuePair<string, JsonElement>("nodes", default));
                continue;
            }

            properties.Add(new KeyValuePair<string, JsonElement>(property.Name, property.Value));
        }

        WriteDocument(destination, layout, encoder.Declarations, properties, (writer, name, value) =>
        {
            if (name == TablesName && tables is not null)
            {
                writer.WriteStartObject();
                foreach (var table in tables)
                {
                    writer.WritePropertyName(table.Key);
                    writer.WriteStartObject();
                    foreach (var node in table.Value)
                    {
                        writer.WritePropertyName(node.Key);
                        encoder.Node(writer, node.Value, asRow: true);
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
                return true;
            }

            if (name == "nodes" && classless is not null)
            {
                writer.WriteStartObject();
                foreach (var node in classless)
                {
                    writer.WritePropertyName(node.Key);
                    encoder.Node(writer, node.Value);
                }

                writer.WriteEndObject();
                return true;
            }

            if (name == "geometry" && value.ValueKind == JsonValueKind.Object)
            {
                writer.WriteStartObject();
                using var shapes = SortedProperties.Of(value);
                foreach (var shape in shapes)
                {
                    writer.WritePropertyName(shape.Key);
                    encoder.Shape(writer, shape.Value);
                }

                writer.WriteEndObject();
                return true;
            }

            return false;
        });
    }

    /// <summary>
    /// Nodes in key order, parted into those without a text class, which version 2 writes in <c>nodes</c>, and a table
    /// for each class, in ordinal order of the classes, each in key order.
    /// </summary>
    private static void Group(SortedProperties sorted, out List<KeyValuePair<string, JsonElement>> classless, out SortedDictionary<string, List<KeyValuePair<string, JsonElement>>> tables)
    {
        classless = new List<KeyValuePair<string, JsonElement>>();
        tables = new SortedDictionary<string, List<KeyValuePair<string, JsonElement>>>(StringComparer.Ordinal);
        foreach (var node in sorted)
        {
            if (Json.Text(Json.Get(node.Value, "class")) is not { } type)
            {
                classless.Add(node);
                continue;
            }

            if (!tables.TryGetValue(type, out var rows)) tables[type] = rows = new List<KeyValuePair<string, JsonElement>>();
            rows.Add(node);
        }
    }

    /// <summary>
    /// Writes the top level of a version 2 document in key order: <c>declarations</c>, <c>schemaVersion</c> <see cref="Version"/>, and
    /// the given members, each by <paramref name="write"/> or, when that returns false, sorted as it is.
    /// </summary>
    internal static void WriteDocument(Stream destination, CaptureLayout layout, Declarations declarations,
        IEnumerable<KeyValuePair<string, JsonElement>> members, Func<Utf8JsonWriter, string, JsonElement, bool> write)
    {
        var top = new List<KeyValuePair<string, JsonElement>>();
        foreach (var member in members)
        {
            if (member.Key is not ("declarations" or "schemaVersion"))
                top.Add(member);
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
        catch (Exception exception) when (exception is not JsonTextRefusedException
                                          and (JsonException or NotSupportedException or InvalidOperationException
                                              or ArgumentException or FormatException or InvalidDataException))
        {
            // The whole text decides, and says what is wrong in its own words.
        }

        CaptureLimits.Check(json);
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
        if (envelope.Seen.Contains(CaptureEntryReader.NodesName) || envelope.Seen.Contains(TablesName)) capture.Nodes = pass.Nodes;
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
