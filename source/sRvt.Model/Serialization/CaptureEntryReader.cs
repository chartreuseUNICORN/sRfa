// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace sRvt.Serialization;

/// <summary>What one read of a capture file does with what it meets, in the order of the file.</summary>
/// <remarks>
/// The small top-level members arrive whole, the entries of <c>nodes</c>, of each table of <c>tables</c> and of
/// <c>geometry</c> one at a time; a row of a table is a node, with <see cref="RowClass"/> set while it is handed over.
/// A pass is told the <c>declarations</c> of a version 2 file as they arrive; <see cref="Expand"/> decodes an entry
/// against them, and gives a row its class, so a pass can work on the expanded form of either version.
/// </remarks>
internal abstract class CaptureEntryPass
{
    private JsonElement _declarations;

    /// <summary>Set when the file is not one an entry at a time can read; the caller then reads it whole.</summary>
    public bool GaveUp { get; set; }

    /// <summary>Whether the file has <c>declarations</c>.</summary>
    public bool HasDeclarations => _declarations.ValueKind != JsonValueKind.Undefined;

    /// <summary>The declarations read so far: empty until they arrive.</summary>
    public Declarations Declarations { get; private set; } = Declarations.Empty;

    /// <summary>Problems in the declarations, when the pass collects them.</summary>
    public List<string>? DeclarationProblems { get; private set; }

    /// <summary>Whether a node or shape came before them.</summary>
    protected bool SawEntries { get; private set; }

    /// <summary>The table of the node at hand, which is its class; null for a node of <c>nodes</c>.</summary>
    protected string? RowClass { get; private set; }

    /// <summary>Whether a row of <c>tables</c> came, which only version 2 has.</summary>
    public bool SawRows { get; private set; }

    /// <summary>
    /// Whether <c>declarations</c> are read leniently: their problems collected, and what is wrong left out. Otherwise
    /// the first problem throws <see cref="JsonException"/>.
    /// </summary>
    protected virtual bool Lenient => false;

    /// <summary>A small top-level member, cloned.</summary>
    public virtual void Member(string name, JsonElement value)
    {
        if (name != "declarations") return;

        // Entries already read were read without them, and the meaning of a file must not depend on its order.
        if (SawEntries)
        {
            GaveUp = true;
            return;
        }

        _declarations = value;
        DeclarationProblems = Lenient ? new List<string>() : null;
        Declarations = Declarations.Read(value, DeclarationProblems);
    }

    /// <param name="node">A node, or a shape.</param>
    /// <param name="key">Its key.</param>
    /// <param name="element">It, as written.</param>
    /// <param name="rowClass">For a row of <c>tables</c>, its table.</param>
    public void Entry(bool node, string key, JsonElement element, string? rowClass = null)
    {
        SawEntries = true;
        if (rowClass is not null) SawRows = true;
        if (GaveUp) return;
        RowClass = rowClass;
        try
        {
            if (node)
                Node(key, element);
            else
                Shape(key, element);
        }
        finally
        {
            RowClass = null;
        }
    }

    /// <summary>Where the node or shape at hand is, for problems: <c>nodes['k']</c>, <c>tables['C']['k']</c> or <c>geometry['k']</c>.</summary>
    protected string Where(bool node, string key) =>
        !node ? $"geometry['{key}']" : RowClass is null ? $"nodes['{key}']" : $"{CaptureCodec.TablesName}['{RowClass}']['{key}']";

    protected abstract void Node(string key, JsonElement element);

    protected abstract void Shape(string key, JsonElement element);

    /// <summary>
    /// The expanded form of an entry, decoded against the declarations; <paramref name="problems"/> as
    /// <see cref="DeclaredValueDecoder"/> takes it.
    /// </summary>
    public JsonDocument Expand(bool node, string key, JsonElement element, List<string>? problems)
    {
        var decoder = new DeclaredValueDecoder(Declarations, problems);
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, CaptureCodec.WriterOptions))
        {
            if (node)
                decoder.Node(writer, element, Where(node, key), RowClass);
            else
                decoder.Shape(writer, element, Where(node, key));
        }

        output.Position = 0; // the Stream overload: the byte[] one needs System.Memory on .NET Framework

        return JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = CanonicalJson.Options.DeserializeOptions.MaxDepth });
    }
}

/// <summary>
/// Reads a project capture an entry at a time: the serializer reads a map an entry at a time from a stream, and the
/// maps here keep nothing, so only one node or shape is in memory.
/// </summary>
/// <remarks>
/// A top-level name in another case, or given twice, and a null map, give up: then the meaning of the file depends
/// on how the whole of it is bound. Unknown names are collected in <see cref="CaptureEnvelope.Extra"/>.
/// </remarks>
internal static class CaptureEntryReader
{
    internal const string NodesName = "nodes";
    internal const string GeometryName = "geometry";

    /// <summary>The pass of the map being read. One pass at a time on a thread.</summary>
    [ThreadStatic]
    private static CaptureEntryPass? _current;

    private static readonly JsonSerializerOptions Options = new()
    {
        // Names must be as written; anything else lands in Extra.
        PropertyNameCaseInsensitive = false,
        MaxDepth = CanonicalJson.Options.DeserializeOptions.MaxDepth
    };

    /// <summary>Reads the stream <paramref name="open"/> gives, refusing bytes that are not UTF-8 and text that breaks <see cref="CaptureLimits"/>.</summary>
    /// <returns>Null when the pass or the envelope gave up.</returns>
    public static CaptureEnvelope? Read(Func<Stream> open, CaptureEntryPass pass)
    {
        var previous = _current;
        _current = pass;
        try
        {
            using var source = open();
            using var checkedSource = new Utf8CheckingStream(source);
            var envelope = JsonSerializer.Deserialize<CaptureEnvelope>(checkedSource, Options);
            if (envelope is null || envelope.GaveUp || pass.GaveUp) return null;

            // Rows in a file older than version 2 are no nodes: the whole text decides what they are.
            var version = envelope.Small.TryGetValue("schemaVersion", out var number) && number.ValueKind == JsonValueKind.Number
                                                                                       && number.TryGetInt32(out var parsed) ? parsed : 0;
            if (pass.SawRows && version < CaptureCodec.Version) return null;
            return envelope;
        }
        finally
        {
            _current = previous;
        }
    }

    /// <summary>The top level of a capture: the two maps handed to the pass an entry at a time, the rest kept as it is.</summary>
    internal sealed class CaptureEnvelope
    {
        private readonly CaptureEntryPass _pass = _current ?? throw new InvalidOperationException("No capture pass is running.");

        /// <summary>The known names, in the order of the file.</summary>
        public List<string> Seen { get; } = new();

        public Dictionary<string, JsonElement> Small { get; } = new(StringComparer.Ordinal);

        public bool GaveUp { get; private set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }

        [JsonPropertyName("capturedUtc")] public JsonElement CapturedUtc { get => default; set => Keep("capturedUtc", value); }
        [JsonPropertyName("coverage")] public JsonElement Coverage { get => default; set => Keep("coverage", value); }
        [JsonPropertyName("declarations")] public JsonElement Declarations { get => default; set => Keep("declarations", value); }
        [JsonPropertyName("kind")] public JsonElement Kind { get => default; set => Keep("kind", value); }
        [JsonPropertyName("revitVersion")] public JsonElement RevitVersion { get => default; set => Keep("revitVersion", value); }
        [JsonPropertyName("schemaVersion")] public JsonElement SchemaVersion { get => default; set => Keep("schemaVersion", value); }
        [JsonPropertyName("scope")] public JsonElement Scope { get => default; set => Keep("scope", value); }
        [JsonPropertyName("scopeManifestHash")] public JsonElement ScopeManifestHash { get => default; set => Keep("scopeManifestHash", value); }
        [JsonPropertyName("source")] public JsonElement Source { get => default; set => Keep("source", value); }
        [JsonPropertyName("types")] public JsonElement Types { get => default; set => Keep("types", value); }
        [JsonPropertyName("warnings")] public JsonElement Warnings { get => default; set => Keep("warnings", value); }

        [JsonPropertyName(NodesName)]
        public NodeMap? Nodes { get => null; set => Map(NodesName, value); }

        [JsonPropertyName(GeometryName)]
        public ShapeMap? Geometry { get => null; set => Map(GeometryName, value); }

        [JsonPropertyName(CaptureCodec.TablesName)]
        public TableMap? Tables { get => null; set => Map(CaptureCodec.TablesName, value); }

        /// <summary>Whether a name of <see cref="Extra"/> is a known name in another case, which the model binds.</summary>
        public bool ExtraMatchesKnownName()
        {
            if (Extra is null) return false;
            foreach (var name in Extra.Keys)
            {
                if (typeof(CaptureEnvelope).GetProperty(name,
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.IgnoreCase) is { } property
                    && property.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false).Length > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private void Keep(string name, JsonElement value)
        {
            if (!See(name)) return;
            var clone = value.Clone();
            Small[name] = clone;
            _pass.Member(name, clone);
        }

        private void Map(string name, object? value)
        {
            if (See(name) && value is null) GaveUp = true;
        }

        private bool See(string name)
        {
            if (Seen.Contains(name))
            {
                GaveUp = true;
                return false;
            }

            Seen.Add(name);
            return true;
        }
    }

    internal sealed class NodeMap : EntryMap
    {
        protected override bool IsNodes => true;
    }

    /// <summary>
    /// The name of a table of <c>tables</c>. It is a key type of its own for its converter: the serializer reads a
    /// dictionary key before it reads the value, so the rows of a table arrive knowing their class.
    /// </summary>
    [JsonConverter(typeof(TableNameConverter))]
    internal sealed class TableName(string text)
    {
        public string Text { get; } = text;

        public override bool Equals(object? obj) => obj is TableName other && other.Text == Text;

        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Text);
    }

    internal sealed class TableNameConverter : JsonConverter<TableName>
    {
        public override TableName Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("A table name is only a key.");

        public override void Write(Utf8JsonWriter writer, TableName value, JsonSerializerOptions options) =>
            throw new NotSupportedException("A table name is only read.");

        public override TableName ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            string text;
            try
            {
                text = reader.GetString()!;
            }
            catch (InvalidOperationException ex)
            {
                // Half of a surrogate pair: the checks of the bytes refuse it first, so this is only a backstop.
                throw new JsonException("A table name is not valid text.", ex);
            }

            var name = new TableName(text);
            _table = name.Text;
            return name;
        }

        public override void WriteAsPropertyName(Utf8JsonWriter writer, TableName value, JsonSerializerOptions options) =>
            throw new NotSupportedException("A table name is only read.");
    }

    /// <summary>The table whose rows are being read, set by <see cref="TableNameConverter"/>.</summary>
    [ThreadStatic]
    private static string? _table;

    /// <summary>The rows of one table: each goes to the pass as a node of that class.</summary>
    internal sealed class RowMap : EntryMap
    {
        protected override bool IsNodes => true;

        protected override string? RowClass { get; } = _table ?? throw new InvalidOperationException("A table was read without its name.");
    }

    /// <summary><c>tables</c>, which keeps nothing: its tables hand their rows to the pass as they are read.</summary>
    internal sealed class TableMap : IDictionary<TableName, RowMap>
    {
        private readonly CaptureEntryPass _pass = _current ?? throw new InvalidOperationException("No capture pass is running.");
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);

        /// <summary>
        /// A table named twice, or one that is null rather than an object of rows, gives up: the whole text reports it.
        /// The serializer hands a null table over as a null map, having read no rows.
        /// </summary>
        private void Visit(TableName key, RowMap? value)
        {
            if (!_names.Add(key.Text) || value is null) _pass.GaveUp = true;
        }

        public RowMap this[TableName key]
        {
            get => throw new NotSupportedException();
            set => Visit(key, value);
        }

        public void Add(TableName key, RowMap value) => Visit(key, value);

        public void Add(KeyValuePair<TableName, RowMap> item) => Visit(item.Key, item.Value);

        public bool IsReadOnly => false;

        public int Count => 0;

        public ICollection<TableName> Keys => Array.Empty<TableName>();

        public ICollection<RowMap> Values => Array.Empty<RowMap>();

        public bool ContainsKey(TableName key) => false;

        public bool TryGetValue(TableName key, out RowMap value)
        {
            value = null!;
            return false;
        }

        public bool Remove(TableName key) => false;

        public bool Remove(KeyValuePair<TableName, RowMap> item) => false;

        public void Clear()
        {
        }

        public bool Contains(KeyValuePair<TableName, RowMap> item) => false;

        public void CopyTo(KeyValuePair<TableName, RowMap>[] array, int arrayIndex)
        {
        }

        public IEnumerator<KeyValuePair<TableName, RowMap>> GetEnumerator() =>
            ((IEnumerable<KeyValuePair<TableName, RowMap>>)Array.Empty<KeyValuePair<TableName, RowMap>>()).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class ShapeMap : EntryMap
    {
        protected override bool IsNodes => false;
    }

    /// <summary>A map that keeps nothing: each entry the serializer adds goes to the pass.</summary>
    internal abstract class EntryMap : IDictionary<string, JsonElement>
    {
        private readonly CaptureEntryPass _pass = _current ?? throw new InvalidOperationException("No capture pass is running.");

        protected abstract bool IsNodes { get; }

        protected virtual string? RowClass => null;

        private void Visit(string key, JsonElement value) => _pass.Entry(IsNodes, key, value, RowClass);

        public JsonElement this[string key]
        {
            get => throw new NotSupportedException();
            set => Visit(key, value);
        }

        public void Add(string key, JsonElement value) => Visit(key, value);

        public void Add(KeyValuePair<string, JsonElement> item) => Visit(item.Key, item.Value);

        public bool IsReadOnly => false;

        public int Count => 0;

        public ICollection<string> Keys => Array.Empty<string>();

        public ICollection<JsonElement> Values => Array.Empty<JsonElement>();

        public bool ContainsKey(string key) => false;

        public bool TryGetValue(string key, out JsonElement value)
        {
            value = default;
            return false;
        }

        public bool Remove(string key) => false;

        public bool Remove(KeyValuePair<string, JsonElement> item) => false;

        public void Clear()
        {
        }

        public bool Contains(KeyValuePair<string, JsonElement> item) => false;

        public void CopyTo(KeyValuePair<string, JsonElement>[] array, int arrayIndex)
        {
        }

        public IEnumerator<KeyValuePair<string, JsonElement>> GetEnumerator() =>
            ((IEnumerable<KeyValuePair<string, JsonElement>>)Array.Empty<KeyValuePair<string, JsonElement>>()).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// Passes bytes through, refusing what <see cref="CanonicalJson.ReadText"/> refuses: bytes that are not UTF-8, and
    /// text that breaks <see cref="CaptureLimits"/>. A byte-order mark passes, and the serializer skips it, as
    /// <see cref="CanonicalJson.ReadText"/> drops it.
    /// </summary>
    private sealed class Utf8CheckingStream : Stream
    {
        private readonly Stream _inner;
        private readonly Decoder _decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetDecoder();
        private readonly JsonTextCheck _check = new();
        private char[] _chars = new char[4096];
        private long _position;

        public Utf8CheckingStream(Stream inner) => _inner = inner;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            if (read == 0)
            {
                _decoder.Convert(Array.Empty<byte>(), 0, 0, _chars, 0, _chars.Length, flush: true, out _, out _, out _);
                return 0;
            }

            if (_chars.Length < read) _chars = new char[read];
            _decoder.Convert(buffer, offset, read, _chars, 0, _chars.Length, flush: false, out _, out _, out _);
            _check.Feed(_inner, buffer, offset, read);
            _position += read;
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>A string read as UTF-8 a part at a time, without a copy of the whole of it.</summary>
internal sealed class StringUtf8Stream : Stream
{
    private readonly string _text;
    private readonly Encoder _encoder = new UTF8Encoding(false).GetEncoder();
    private readonly char[] _chars = new char[4096];
    private readonly byte[] _bytes = new byte[3 * 4096 + 4];
    private int _next;
    private int _start;
    private int _end;

    public StringUtf8Stream(string text) => _text = text;

    public override int Read(byte[] buffer, int offset, int count)
    {
        while (_start == _end)
        {
            if (_done) return 0;
            var take = Math.Min(_chars.Length, _text.Length - _next);
            _text.CopyTo(_next, _chars, 0, take);
            _next += take;
            _done = _next >= _text.Length;
            // A high surrogate at the end of a part is held by the encoder until its pair comes.
            _end = _encoder.GetBytes(_chars, 0, take, _bytes, 0, _done);
            _start = 0;
        }

        var copy = Math.Min(count, _end - _start);
        Buffer.BlockCopy(_bytes, _start, buffer, offset, copy);
        _start += copy;
        return copy;
    }

    private bool _done;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
