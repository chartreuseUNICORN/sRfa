// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace sRvt.Serialization;

/// <summary>One node in its expanded form, and the geometry it is given apart from its text, if any.</summary>
internal readonly struct NodeEntry(string key, JsonDocument node, JsonDocument? geometry) : IDisposable
{
    public string Key { get; } = key;

    public JsonDocument Node { get; } = node;

    /// <summary>The value of the node's <c>geometry</c>, when it is not in <see cref="Node"/>.</summary>
    public JsonDocument? Geometry { get; } = geometry;

    public void Dispose()
    {
        Node.Dispose();
        Geometry?.Dispose();
    }
}

/// <summary>
/// Writes version 2 project captures without the whole document as one tree: the declarations are derived in a first
/// pass over the nodes and shapes, which are then encoded one at a time as they are written in a second.
/// </summary>
/// <remarks>
/// <para>
/// The bytes are those of <see cref="CaptureCodec.Encode(string, CaptureLayout)"/> of the capture's canonical JSON. A
/// capture this cannot take apart safely is encoded whole instead, which gives the same bytes and costs more memory:
/// a key with half a surrogate pair, which sorts differently as text and as written, and a text that is not as this
/// library writes one (see <see cref="WriteText"/>).
/// </para>
/// </remarks>
internal static class CaptureWriter
{
    private const int FlushThreshold = 64 * 1024;

    /// <summary>A capture whose nodes are all in memory.</summary>
    public static void Write(DocumentCapture capture, Stream destination, CaptureLayout layout)
    {
        if (HasOddKeys(capture.Nodes?.Keys) || HasOddKeys(capture.Geometry?.Keys))
        {
            WriteWhole(capture, destination, layout);
            return;
        }

        var nodes = capture.Nodes;
        WriteModel(capture, () => nodes is null ? Enumerable.Empty<NodeEntry>() : Sorted(nodes), destination, layout);
    }

    /// <summary>Whether a key cannot be sorted as it is written.</summary>
    public static bool HasOddKeys(IEnumerable<string>? keys) => keys?.Any(CanonicalJsonStreamWriter.HasLoneSurrogate) == true;

    /// <summary>The nodes of a map in key order, each converted when it is reached.</summary>
    public static IEnumerable<NodeEntry> Sorted(IEnumerable<KeyValuePair<string, Node>> nodes) =>
        nodes.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new NodeEntry(p.Key, ToDocument(p.Value), null));

    public static JsonDocument ToDocument<T>(T value) => JsonSerializer.SerializeToDocument(value, CanonicalJsonStreamWriter.EntryOptions);

    /// <summary>The whole capture as one text, then encoded.</summary>
    private static void WriteWhole(DocumentCapture capture, Stream destination, CaptureLayout layout)
    {
        using var bytes = new MemoryStream();
        CanonicalJson.Write(capture, bytes, indented: false);
        bytes.Position = 0; // the Stream overload: the byte[] one needs System.Memory on .NET Framework
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = CanonicalJson.Options.DeserializeOptions.MaxDepth });
        CaptureCodec.EncodeExpanded(document.RootElement, destination, layout);
    }

    /// <param name="envelope">The capture; its <see cref="DocumentCapture.Nodes"/> are not read, only whether there are any.</param>
    /// <param name="nodes">The nodes in ordinal key order, which is enumerated twice. Each entry is disposed here.</param>
    /// <param name="destination">Where the text goes.</param>
    /// <param name="layout">Its layout.</param>
    public static void WriteModel(DocumentCapture envelope, Func<IEnumerable<NodeEntry>> nodes, Stream destination, CaptureLayout layout)
    {
        var shapes = envelope.Geometry?.OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        var builder = new DeclarationsBuilder();
        foreach (var entry in nodes())
        {
            using (entry) builder.ObserveNode(entry.Node.RootElement);
        }

        foreach (var shape in shapes ?? new List<KeyValuePair<string, GeometryBlob>>())
        {
            using var document = ToDocument(shape.Value);
            builder.ObserveShape(document.RootElement);
        }

        var encoder = new DeclaredValueEncoder(builder.Build());
        using var rest = Rest(envelope);
        CaptureCodec.WriteDocument(destination, layout, encoder.Declarations, rest.RootElement.EnumerateObject(), (writer, name, _) =>
        {
            if (name == CaptureEntryReader.NodesName)
            {
                writer.WriteStartObject();
                foreach (var entry in nodes())
                {
                    using (entry)
                    {
                        writer.WritePropertyName(entry.Key);
                        if (entry.Geometry is { } geometry)
                            encoder.Node(writer, entry.Node.RootElement, CaptureEntryReader.GeometryName, geometry.RootElement);
                        else
                            encoder.Node(writer, entry.Node.RootElement);
                    }

                    if (writer.BytesPending > FlushThreshold) writer.Flush();
                }

                writer.WriteEndObject();
                return true;
            }

            if (name == CaptureEntryReader.GeometryName && shapes is not null)
            {
                writer.WriteStartObject();
                foreach (var shape in shapes)
                {
                    using var document = ToDocument(shape.Value);
                    writer.WritePropertyName(shape.Key);
                    encoder.Shape(writer, document.RootElement);
                    if (writer.BytesPending > FlushThreshold) writer.Flush();
                }

                writer.WriteEndObject();
                return true;
            }

            return false;
        });
    }

    /// <summary>The capture's canonical JSON with <c>nodes</c> and <c>geometry</c> empty, where it has them.</summary>
    private static JsonDocument Rest(DocumentCapture envelope)
    {
        Action<Utf8JsonWriter> empty = writer =>
        {
            writer.WriteStartObject();
            writer.WriteEndObject();
        };

        using var bytes = new MemoryStream();
        CanonicalJsonStreamWriter.Write(envelope, bytes, indented: false,
            new Dictionary<string, Action<Utf8JsonWriter>>(StringComparer.Ordinal)
            {
                [CaptureEntryReader.NodesName] = empty,
                [CaptureEntryReader.GeometryName] = empty
            });
        bytes.Position = 0; // the Stream overload: the byte[] one needs System.Memory on .NET Framework
        return JsonDocument.Parse(bytes);
    }

    /// <summary>
    /// Version 2 of the project capture that <paramref name="open"/> gives, of version 1 or 2, keeping what this library
    /// does not know. It is read twice, an entry at a time, when it is as this library writes one: its sections in
    /// key order, each named once and as written, and the keys of <c>nodes</c> and <c>geometry</c> in order. Otherwise
    /// <paramref name="whole"/> is encoded as one tree.
    /// </summary>
    /// <exception cref="JsonException">Not a project capture of version 1 or 2, or content with no version 2 encoding.</exception>
    public static void WriteText(Func<Stream> open, Func<string> whole, Stream destination, CaptureLayout layout)
    {
        CaptureEntryReader.CaptureEnvelope? envelope = null;
        var observe = new ObservePass();
        try
        {
            envelope = CaptureEntryReader.Read(open, observe);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException
                                              or ArgumentException or FormatException or InvalidDataException)
        {
            // The whole text decides, and says what is wrong in its own words.
        }

        if (envelope is null || envelope.ExtraMatchesKnownName() || MapsOutOfOrder(envelope))
        {
            CaptureCodec.Encode(whole(), destination, layout);
            return;
        }

        using (var head = Head(envelope))
            CaptureCodec.RequireProject(head.RootElement);

        var members = new List<KeyValuePair<string, JsonElement?>>();
        foreach (var pair in envelope.Small)
        {
            if (pair.Key is not ("declarations" or "schemaVersion")) members.Add(new KeyValuePair<string, JsonElement?>(pair.Key, pair.Value));
        }

        foreach (var pair in envelope.Extra ?? new Dictionary<string, JsonElement>())
            members.Add(new KeyValuePair<string, JsonElement?>(pair.Key, pair.Value));
        foreach (var map in new[] { CaptureEntryReader.NodesName, CaptureEntryReader.GeometryName })
        {
            if (envelope.Seen.Contains(map)) members.Add(new KeyValuePair<string, JsonElement?>(map, null));
        }

        members.Add(new KeyValuePair<string, JsonElement?>("declarations", null));
        members.Add(new KeyValuePair<string, JsonElement?>("schemaVersion", null));
        members.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

        var write = new WritePass(destination, layout, new DeclaredValueEncoder(observe.Builder.Build()), members);
        if (CaptureEntryReader.Read(open, write) is null)
            throw new InvalidOperationException("The capture changed between the two reads of it.");
        write.Finish();
    }

    /// <summary>Version 2 writes <c>geometry</c> before <c>nodes</c>, so a text that has them the other way is read whole.</summary>
    private static bool MapsOutOfOrder(CaptureEntryReader.CaptureEnvelope envelope)
    {
        var nodes = envelope.Seen.IndexOf(CaptureEntryReader.NodesName);
        var geometry = envelope.Seen.IndexOf(CaptureEntryReader.GeometryName);
        return nodes >= 0 && geometry > nodes;
    }

    /// <summary>The small members, for the checks of kind and version.</summary>
    private static JsonDocument Head(CaptureEntryReader.CaptureEnvelope envelope)
    {
        using var bytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(bytes, CaptureCodec.WriterOptions))
        {
            writer.WriteStartObject();
            foreach (var pair in envelope.Small)
            {
                writer.WritePropertyName(pair.Key);
                pair.Value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        bytes.Position = 0; // the Stream overload: the byte[] one needs System.Memory on .NET Framework

        return JsonDocument.Parse(bytes);
    }

    /// <summary>Derives the declarations, and gives up on keys that are not in order.</summary>
    private sealed class ObservePass : CaptureEntryPass
    {
        private string? _lastNode;
        private string? _lastShape;

        public DeclarationsBuilder Builder { get; } = new();

        protected override void Node(string key, JsonElement element)
        {
            if (!InOrder(ref _lastNode, key)) return;
            using var expanded = HasDeclarations ? Expand(node: true, key, element, null) : null;
            Builder.ObserveNode(expanded?.RootElement ?? element);
        }

        protected override void Shape(string key, JsonElement element)
        {
            if (!InOrder(ref _lastShape, key)) return;
            using var expanded = HasDeclarations ? Expand(node: false, key, element, null) : null;
            Builder.ObserveShape(expanded?.RootElement ?? element);
        }

        private bool InOrder(ref string? last, string key)
        {
            if ((last is not null && string.CompareOrdinal(last, key) >= 0) || CanonicalJsonStreamWriter.HasLoneSurrogate(key))
            {
                GaveUp = true;
                return false;
            }

            last = key;
            return true;
        }
    }

    /// <summary>
    /// Writes the document while it is read: the members before a map are written when its first entry arrives, the
    /// map's entries as they arrive, and the rest at the end. The members come from the first read.
    /// </summary>
    private sealed class WritePass : CaptureEntryPass
    {
        private readonly JsonLayout _layout;
        private readonly Utf8JsonWriter _writer;
        private readonly DeclaredValueEncoder _encoder;
        private readonly List<KeyValuePair<string, JsonElement?>> _members;
        private int _next;
        private string? _open;

        public WritePass(Stream destination, CaptureLayout layout, DeclaredValueEncoder encoder, List<KeyValuePair<string, JsonElement?>> members)
        {
            _layout = new JsonLayout(destination, layout);
            _writer = new Utf8JsonWriter(_layout, CaptureCodec.WriterOptions);
            _encoder = encoder;
            _members = members;
            _writer.WriteStartObject();
        }

        protected override void Node(string key, JsonElement element) => Write(CaptureEntryReader.NodesName, key, element);

        protected override void Shape(string key, JsonElement element) => Write(CaptureEntryReader.GeometryName, key, element);

        public void Finish()
        {
            Close();
            WriteMembersBefore(null);
            _writer.WriteEndObject();
            _writer.Dispose();
            _layout.End();
        }

        private void Write(string map, string key, JsonElement element)
        {
            if (_open != map)
            {
                Close();
                WriteMembersBefore(map);
                _writer.WritePropertyName(map);
                _writer.WriteStartObject();
                _open = map;
                _next++;
            }

            using var expanded = HasDeclarations ? Expand(map == CaptureEntryReader.NodesName, key, element, null) : null;
            _writer.WritePropertyName(key);
            if (map == CaptureEntryReader.NodesName)
                _encoder.Node(_writer, expanded?.RootElement ?? element);
            else
                _encoder.Shape(_writer, expanded?.RootElement ?? element);

            if (_writer.BytesPending > FlushThreshold) _writer.Flush();
        }

        private void Close()
        {
            if (_open is null) return;
            _writer.WriteEndObject();
            _open = null;
        }

        /// <summary>Every member not yet written that sorts before <paramref name="map"/>, or all of them for null.</summary>
        private void WriteMembersBefore(string? map)
        {
            for (; _next < _members.Count; _next++)
            {
                var (name, value) = (_members[_next].Key, _members[_next].Value);
                if (name == map) return;

                _writer.WritePropertyName(name);
                if (name == "declarations")
                {
                    _encoder.Declarations.WriteTo(_writer);
                }
                else if (name == "schemaVersion")
                {
                    _writer.WriteNumberValue(CaptureCodec.Version);
                }
                else if (value is { } small)
                {
                    CanonicalJsonStreamWriter.WriteSorted(_writer, small);
                }
                else
                {
                    // A map with no entries.
                    _writer.WriteStartObject();
                    _writer.WriteEndObject();
                }

                if (_writer.BytesPending > FlushThreshold) _writer.Flush();
            }
        }
    }
}
