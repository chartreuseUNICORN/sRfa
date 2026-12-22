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
        if (HasOddKeys(capture.Nodes?.Keys) || HasOddKeys(capture.Nodes?.Values.Select(n => n?.Class ?? ""))
            || HasOddKeys(capture.Geometry?.Keys))
        {
            WriteWhole(capture, destination, layout);
            return;
        }

        var nodes = capture.Nodes;
        WriteModel(capture, () => nodes is null ? Enumerable.Empty<NodeEntry>() : Sorted(nodes), destination, layout);
    }

    /// <summary>Whether a key cannot be sorted as it is written.</summary>
    public static bool HasOddKeys(IEnumerable<string>? keys) => keys?.Any(CanonicalJsonStreamWriter.HasLoneSurrogate) == true;

    /// <summary>The nodes of a map in <see cref="TableOrder"/>, each converted when it is reached.</summary>
    public static IEnumerable<NodeEntry> Sorted(IEnumerable<KeyValuePair<string, Node>> nodes) =>
        nodes.OrderBy(p => new KeyValuePair<string, string?>(p.Key, p.Value?.Class), TableOrder)
            .Select(p => new NodeEntry(p.Key, ToDocument(p.Value), null));

    /// <summary>
    /// The order version 2 writes nodes in, as pairs of key and class: those without a class first, which go in
    /// <c>nodes</c>, then by class, which is the order of the tables, and within each by key.
    /// </summary>
    public static IComparer<KeyValuePair<string, string?>> TableOrder { get; } = Comparer<KeyValuePair<string, string?>>.Create((a, b) =>
    {
        var aClass = string.IsNullOrEmpty(a.Value) ? null : a.Value;
        var bClass = string.IsNullOrEmpty(b.Value) ? null : b.Value;
        if (aClass is null != bClass is null) return aClass is null ? -1 : 1;
        var byClass = string.CompareOrdinal(aClass, bClass);
        return byClass != 0 ? byClass : string.CompareOrdinal(a.Key, b.Key);
    });

    public static JsonDocument ToDocument<T>(T value) =>
        CaptureLimits.Serializing(() => JsonSerializer.SerializeToDocument(value, CanonicalJsonStreamWriter.EntryOptions));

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
    /// <param name="nodes">The nodes in <see cref="TableOrder"/>, which is enumerated twice. Each entry is disposed here.</param>
    /// <param name="destination">Where the text goes.</param>
    /// <param name="layout">Its layout.</param>
    public static void WriteModel(DocumentCapture envelope, Func<IEnumerable<NodeEntry>> nodes, Stream destination, CaptureLayout layout)
    {
        var shapes = envelope.Geometry?.OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        var builder = new DeclarationsBuilder();
        var classless = false;
        foreach (var entry in nodes())
        {
            using (entry)
            {
                builder.ObserveNode(entry.Node.RootElement);
                classless |= ClassOf(entry) is null;
            }
        }

        foreach (var shape in shapes ?? new List<KeyValuePair<string, GeometryBlob>>())
        {
            using var document = ToDocument(shape.Value);
            builder.ObserveShape(document.RootElement);
        }

        var encoder = new DeclaredValueEncoder(builder.Build());
        using var rest = Rest(envelope);
        var members = new List<KeyValuePair<string, JsonElement>>();
        foreach (var member in rest.RootElement.EnumerateObject())
        {
            if (member.Name != CaptureEntryReader.NodesName)
            {
                members.Add(new KeyValuePair<string, JsonElement>(member.Name, member.Value));
                continue;
            }

            members.Add(new KeyValuePair<string, JsonElement>(CaptureCodec.TablesName, default));
            if (classless) members.Add(new KeyValuePair<string, JsonElement>(CaptureEntryReader.NodesName, default));
        }

        // One pass over the nodes serves both maps: those without a class come first, and nodes sorts before tables.
        using var rows = new Lookahead(nodes().GetEnumerator());
        CaptureCodec.WriteDocument(destination, layout, encoder.Declarations, members, (writer, name, _) =>
        {
            if (name == CaptureEntryReader.NodesName)
            {
                writer.WriteStartObject();
                while (rows.Peek() is { } entry && ClassOf(entry) is null)
                {
                    using (rows.Take())
                    {
                        writer.WritePropertyName(entry.Key);
                        WriteNode(writer, encoder, entry, asRow: false);
                    }

                    if (writer.BytesPending > FlushThreshold) writer.Flush();
                }

                writer.WriteEndObject();
                return true;
            }

            if (name == CaptureCodec.TablesName)
            {
                writer.WriteStartObject();
                string? table = null;
                while (rows.Peek() is { } entry)
                {
                    using (rows.Take())
                    {
                        var type = ClassOf(entry) ?? throw new InvalidOperationException("The nodes are not in table order.");
                        if (type != table)
                        {
                            if (table is not null) writer.WriteEndObject();
                            writer.WritePropertyName(type);
                            writer.WriteStartObject();
                            table = type;
                        }

                        writer.WritePropertyName(entry.Key);
                        WriteNode(writer, encoder, entry, asRow: true);
                    }

                    if (writer.BytesPending > FlushThreshold) writer.Flush();
                }

                if (table is not null) writer.WriteEndObject();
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

    /// <summary>The node's class, when it is non-empty text: then it is a row of that table.</summary>
    private static string? ClassOf(NodeEntry entry) => Json.Text(Json.Get(entry.Node.RootElement, "class"));

    private static void WriteNode(Utf8JsonWriter writer, DeclaredValueEncoder encoder, NodeEntry entry, bool asRow)
    {
        if (entry.Geometry is { } geometry)
            encoder.Node(writer, entry.Node.RootElement, CaptureEntryReader.GeometryName, geometry.RootElement, asRow);
        else
            encoder.Node(writer, entry.Node.RootElement, asRow: asRow);
    }

    /// <summary>An enumerator that can look at its next entry before taking it.</summary>
    private sealed class Lookahead(IEnumerator<NodeEntry> inner) : IDisposable
    {
        private NodeEntry? _next;

        public NodeEntry? Peek()
        {
            if (_next is null && inner.MoveNext()) _next = inner.Current;
            return _next;
        }

        public NodeEntry Take()
        {
            var entry = Peek() ?? throw new InvalidOperationException("No node is left.");
            _next = null;
            return entry;
        }

        public void Dispose()
        {
            _next?.Dispose();
            inner.Dispose();
        }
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
    /// does not know. It is read twice, an entry at a time, when it is as this library writes one: its sections each
    /// named once and as written, the keys of <c>geometry</c> in order, and no key of a node twice. Otherwise
    /// <paramref name="whole"/> is encoded as one tree.
    /// </summary>
    /// <remarks>
    /// The shapes are written as the second read reaches them. The nodes are encoded as it reaches them into a
    /// temporary file, and written from there a table at a time once the read is done, so they may be in any order.
    /// </remarks>
    /// <exception cref="JsonException">Not a project capture of version 1 or 2, or content with no version 2 encoding.</exception>
    public static void WriteText(Func<Stream> open, Func<string> whole, Stream destination, CaptureLayout layout)
    {
        CaptureEntryReader.CaptureEnvelope? envelope = null;
        var observe = new ObservePass();
        try
        {
            envelope = CaptureEntryReader.Read(open, observe);
        }
        catch (Exception exception) when (exception is not JsonTextRefusedException
                                          and (JsonException or NotSupportedException or InvalidOperationException
                                              or ArgumentException or FormatException or InvalidDataException))
        {
            // The whole text decides, and says what is wrong in its own words.
        }

        if (envelope is null || envelope.ExtraMatchesKnownName())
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
        if (envelope.Seen.Contains(CaptureEntryReader.GeometryName))
            members.Add(new KeyValuePair<string, JsonElement?>(CaptureEntryReader.GeometryName, null));
        if (envelope.Seen.Contains(CaptureEntryReader.NodesName) || envelope.Seen.Contains(CaptureCodec.TablesName))
            members.Add(new KeyValuePair<string, JsonElement?>(CaptureCodec.TablesName, null));
        if (observe.Classless)
            members.Add(new KeyValuePair<string, JsonElement?>(CaptureEntryReader.NodesName, null));

        members.Add(new KeyValuePair<string, JsonElement?>("declarations", null));
        members.Add(new KeyValuePair<string, JsonElement?>("schemaVersion", null));
        members.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

        using var write = new WritePass(destination, layout, new DeclaredValueEncoder(observe.Builder.Build()), members);
        if (CaptureEntryReader.Read(open, write) is null)
            throw new InvalidOperationException("The capture changed between the two reads of it.");
        write.Finish();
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

    /// <summary>Derives the declarations, and gives up on shapes out of order, a key of a node given twice, and keys that do not sort as written.</summary>
    private sealed class ObservePass : CaptureEntryPass
    {
        private readonly HashSet<string> _nodes = new(StringComparer.Ordinal);
        private string? _lastShape;

        public DeclarationsBuilder Builder { get; } = new();

        /// <summary>Whether a node has no class, and so goes in <c>nodes</c>.</summary>
        public bool Classless { get; private set; }

        protected override void Node(string key, JsonElement element)
        {
            if (!_nodes.Add(key) || CanonicalJsonStreamWriter.HasLoneSurrogate(key) || CanonicalJsonStreamWriter.HasLoneSurrogate(RowClass ?? ""))
            {
                GaveUp = true;
                return;
            }

            using var expanded = HasDeclarations || RowClass is not null ? Expand(node: true, key, element, null) : null;
            var node = expanded?.RootElement ?? element;
            if (Json.Text(Json.Get(node, "class")) is not { } type) Classless = true;
            else if (CanonicalJsonStreamWriter.HasLoneSurrogate(type)) GaveUp = true;
            Builder.ObserveNode(node);
        }

        protected override void Shape(string key, JsonElement element)
        {
            if ((_lastShape is not null && string.CompareOrdinal(_lastShape, key) >= 0) || CanonicalJsonStreamWriter.HasLoneSurrogate(key))
            {
                GaveUp = true;
                return;
            }

            _lastShape = key;
            using var expanded = HasDeclarations ? Expand(node: false, key, element, null) : null;
            Builder.ObserveShape(expanded?.RootElement ?? element);
        }
    }

    /// <summary>
    /// Writes the document while it is read: the members before <c>geometry</c> when its first shape arrives, the shapes
    /// as they arrive, and the rest at the end, with the nodes from where they were put meanwhile. The members come from
    /// the first read.
    /// </summary>
    private sealed class WritePass : CaptureEntryPass, IDisposable
    {
        private readonly JsonLayout _layout;
        private readonly Utf8JsonWriter _writer;
        private readonly DeclaredValueEncoder _encoder;
        private readonly List<KeyValuePair<string, JsonElement?>> _members;
        private readonly EncodedNodes _nodes = new();
        private int _next;
        private bool _inGeometry;

        public WritePass(Stream destination, CaptureLayout layout, DeclaredValueEncoder encoder, List<KeyValuePair<string, JsonElement?>> members)
        {
            _layout = new JsonLayout(destination, layout);
            _writer = new Utf8JsonWriter(_layout, CaptureCodec.WriterOptions);
            _encoder = encoder;
            _members = members;
            _writer.WriteStartObject();
        }

        protected override void Node(string key, JsonElement element)
        {
            using var expanded = HasDeclarations || RowClass is not null ? Expand(node: true, key, element, null) : null;
            var node = expanded?.RootElement ?? element;
            var type = Json.Text(Json.Get(node, "class"));
            _nodes.Add(key, type, writer => _encoder.Node(writer, node, asRow: type is not null));
        }

        protected override void Shape(string key, JsonElement element)
        {
            if (!_inGeometry)
            {
                WriteMembersBefore(CaptureEntryReader.GeometryName);
                _writer.WritePropertyName(CaptureEntryReader.GeometryName);
                _writer.WriteStartObject();
                _inGeometry = true;
                _next++;
            }

            using var expanded = HasDeclarations ? Expand(node: false, key, element, null) : null;
            _writer.WritePropertyName(key);
            _encoder.Shape(_writer, expanded?.RootElement ?? element);
            if (_writer.BytesPending > FlushThreshold) _writer.Flush();
        }

        public void Finish()
        {
            if (_inGeometry)
            {
                _writer.WriteEndObject();
                _inGeometry = false;
            }

            WriteMembersBefore(null);
            _writer.WriteEndObject();
            _writer.Dispose();
            _layout.End();
        }

        public void Dispose()
        {
            _writer.Dispose();
            _nodes.Dispose();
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
                else if (name == CaptureEntryReader.NodesName && value is null)
                {
                    _nodes.WriteClassless(_writer);
                }
                else if (name == CaptureCodec.TablesName && value is null)
                {
                    _nodes.WriteTables(_writer);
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

    /// <summary>
    /// Nodes already encoded, each kept in a temporary file as its bytes with its key and class in memory, to be written
    /// in <see cref="TableOrder"/> once all have come. The file is deleted when this is disposed.
    /// </summary>
    private sealed class EncodedNodes : IDisposable
    {
        private readonly List<(string Key, string? Class, long Offset, int Length)> _entries = new();
        private readonly MemoryStream _buffer = new();
        private FileStream? _file;
        private long _length;
        private byte[] _read = new byte[1 << 16];
        private bool _sorted;

        public void Add(string key, string? type, Action<Utf8JsonWriter> encode)
        {
            _buffer.SetLength(0);
            using (var writer = new Utf8JsonWriter(_buffer, CaptureCodec.WriterOptions)) encode(writer);

            _file ??= new FileStream(Path.Combine(Path.GetTempPath(), "sRvt-" + Guid.NewGuid().ToString("N") + ".rows"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
            if (_file.Position != _length) _file.Position = _length;
            _file.Write(_buffer.GetBuffer(), 0, (int)_buffer.Length);
            _entries.Add((key, type, _length, (int)_buffer.Length));
            _length += _buffer.Length;
        }

        public void WriteClassless(Utf8JsonWriter writer)
        {
            Sort();
            writer.WriteStartObject();
            foreach (var entry in _entries)
            {
                if (entry.Class is not null) break;
                WriteEntry(writer, entry.Key, entry.Offset, entry.Length);
            }

            writer.WriteEndObject();
        }

        public void WriteTables(Utf8JsonWriter writer)
        {
            Sort();
            writer.WriteStartObject();
            string? table = null;
            foreach (var entry in _entries)
            {
                if (entry.Class is null) continue;
                if (entry.Class != table)
                {
                    if (table is not null) writer.WriteEndObject();
                    writer.WritePropertyName(entry.Class);
                    writer.WriteStartObject();
                    table = entry.Class;
                }

                WriteEntry(writer, entry.Key, entry.Offset, entry.Length);
            }

            if (table is not null) writer.WriteEndObject();
            writer.WriteEndObject();
        }

        private void WriteEntry(Utf8JsonWriter writer, string key, long offset, int length)
        {
            if (_read.Length < length) _read = new byte[Math.Max(length, _read.Length * 2)];
            _file!.Position = offset;
            var done = 0;
            while (done < length)
            {
                var n = _file.Read(_read, done, length - done);
                if (n == 0) throw new EndOfStreamException("The spooled nodes are shorter than they should be.");
                done += n;
            }

            writer.WritePropertyName(key);
            using (var bytes = new MemoryStream(_read, 0, length, writable: false))
            using (var document = JsonDocument.Parse(bytes))
                document.RootElement.WriteTo(writer);
            if (writer.BytesPending > FlushThreshold) writer.Flush();
        }

        private void Sort()
        {
            if (_sorted) return;
            _entries.Sort((a, b) => TableOrder.Compare(new KeyValuePair<string, string?>(a.Key, a.Class), new KeyValuePair<string, string?>(b.Key, b.Class)));
            _sorted = true;
        }

        public void Dispose() => _file?.Dispose();
    }
}
