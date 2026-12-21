// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// <see cref="DocumentCaptureValidator.ValidateFile"/> for a file as this library writes one, read an entry at a
/// time: the same problems, in the same order, as validating its text and the graph parsed from it.
/// </summary>
/// <remarks>
/// <para>
/// The file is read twice. The first pass takes the keys of the nodes and shapes, the duplicate keys inside each,
/// the faces of each shape and the type names used; the second checks each node, then each shape, against those.
/// What stays in memory is a key per node and shape, the small sections, and the problems.
/// </para>
/// <para>
/// <b>Anything unusual gives up</b>, and the caller validates the whole text instead: a byte-order mark, bytes that
/// are not UTF-8, a top-level name that is unknown or spelled in another case or given twice, a duplicate node or
/// shape key, a null map, a kind other than <c>project</c>, a version other than the current number, and any
/// exception. Those are the cases where the meaning of the file depends on how the whole of it is read.
/// </para>
/// </remarks>
internal static class CaptureFileValidation
{
    private const string NodesName = "nodes";
    private const string GeometryName = "geometry";

    /// <summary>The map being read, for the maps the serializer makes. One pass at a time on a thread.</summary>
    [ThreadStatic]
    private static Pass? _current;

    /// <returns>False when the file is not one this can read; then <paramref name="problems"/> is null.</returns>
    public static bool TryValidate(Func<Stream> open, out List<string> problems)
    {
        problems = null!;
        try
        {
            var keys = new KeysPass();
            var envelope = Read(open, keys);
            if (envelope is null || keys.GaveUp) return false;

            var head = Head(envelope);
            if (head is null) return false;

            var checks = new ChecksPass(keys);
            if (Read(open, checks) is null || checks.GaveUp) return false;

            problems = Assemble(head, envelope, keys, checks);
            return true;
        }
        catch (Exception exception) when (IsFallback(exception))
        {
            return false;
        }
    }

    /// <summary>
    /// What reading the whole text would also meet, and report as it always has: a file that is not JSON or not
    /// UTF-8, a value the model cannot hold, or a file that cannot be read. Running out of memory, and any other
    /// failure of the process rather than of the file, goes to the caller: reading the whole text would only make it
    /// worse.
    /// </summary>
    private static bool IsFallback(Exception exception) => exception is JsonException
        or IOException
        or InvalidDataException // the byte-order mark, and a broken .gz
        or DecoderFallbackException
        or NotSupportedException
        or FormatException
        or OverflowException
        or InvalidCastException
        or KeyNotFoundException
        or ArgumentException
        or InvalidOperationException;

    private static Envelope? Read(Func<Stream> open, Pass pass)
    {
        var previous = _current;
        _current = pass;
        try
        {
            using var source = open();
            using var checkedSource = new Utf8CheckingStream(source);
            var envelope = JsonSerializer.Deserialize<Envelope>(checkedSource, Options);
            if (envelope is null || envelope.GaveUp || envelope.Extra is { Count: > 0 }) return null;
            return envelope;
        }
        finally
        {
            _current = previous;
        }
    }

    /// <summary>The capture without its nodes and shapes, bound as <see cref="DocumentCaptureFile.Parse(string)"/> binds it.</summary>
    private static DocumentCapture? Head(Envelope envelope)
    {
        if (!envelope.Small.TryGetValue("kind", out var kind) || kind.ValueKind != JsonValueKind.String
            || kind.GetString() != DocumentKinds.Project)
        {
            return null;
        }

        if (!envelope.Small.TryGetValue("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out var number) || number != SchemaVersions.DocumentCaptureCurrent
            || version.GetRawText() != number.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            return null;
        }

        using var bytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(bytes))
        {
            writer.WriteStartObject();
            foreach (var pair in envelope.Small)
            {
                writer.WritePropertyName(pair.Key);
                pair.Value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        bytes.Position = 0;
        var head = JsonSerializer.Deserialize<DocumentCapture>(bytes, CanonicalJson.Options.DeserializeOptions);
        if (head is null || head.Kind != DocumentKinds.Project || head.SchemaVersion != SchemaVersions.DocumentCaptureCurrent)
            return null;
        return head;
    }

    private static List<string> Assemble(DocumentCapture head, Envelope envelope, KeysPass keys, ChecksPass checks)
    {
        var problems = new List<string>();
        DocumentCaptureValidator.CheckEnvelope(head, problems);

        // Duplicate keys in the order of the document, as one walk over the whole of it would find them.
        foreach (var name in envelope.Seen)
        {
            if (name == NodesName)
                problems.AddRange(keys.NodeDuplicates);
            else if (name == GeometryName)
                problems.AddRange(keys.ShapeDuplicates);
            else if (envelope.Small.TryGetValue(name, out var element) && typeof(DocumentCapture).GetProperty(name,
                         System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
                         | System.Reflection.BindingFlags.IgnoreCase) is { } property)
            {
                DocumentCaptureValidator.FindDuplicateKeys(element, property.PropertyType, $"$['{name}']", problems);
            }
        }

        DocumentCaptureValidator.CheckKeys(keys.NodeKeys, "node", problems);
        DocumentCaptureValidator.CheckKeys(keys.ShapeKeys, "geometry", problems);
        TypesAndCoverageCheck.Run(head, () => keys.Uses, keys.Shapes, keys.Summaries, problems);
        problems.AddRange(checks.NodeProblems);
        problems.AddRange(checks.ShapeProblems);
        return problems;
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        // Names must be as written; anything else lands in Extra, and that gives up.
        PropertyNameCaseInsensitive = false,
        MaxDepth = CanonicalJson.Options.DeserializeOptions.MaxDepth
    };

    /// <summary>What a pass does with each entry of the two maps.</summary>
    private abstract class Pass
    {
        public bool GaveUp { get; set; }

        public abstract void Node(string key, JsonElement element);

        public abstract void Shape(string key, JsonElement element);
    }

    private sealed class KeysPass : Pass
    {
        private readonly HashSet<string> _nodes = new(StringComparer.Ordinal);

        public List<string> NodeKeys { get; } = new();
        public List<string> ShapeKeys { get; } = new();
        public List<string> NodeDuplicates { get; } = new();
        public List<string> ShapeDuplicates { get; } = new();
        public Dictionary<string, int?> FaceCounts { get; } = new(StringComparer.Ordinal);
        public TypeUses Uses { get; } = TypeUses.Empty();
        public int Shapes { get; private set; }
        public int Summaries { get; private set; }

        public bool HasNode(string key) => _nodes.Contains(key);

        public override void Node(string key, JsonElement element)
        {
            if (!_nodes.Add(key))
            {
                GaveUp = true;
                return;
            }

            NodeKeys.Add(key);
            DocumentCaptureValidator.FindDuplicateKeys(element, typeof(Node), $"$['{NodesName}']['{key}']", NodeDuplicates);
            Uses.AddNode(element.Deserialize<Node>(CanonicalJson.Options.DeserializeOptions));
        }

        public override void Shape(string key, JsonElement element)
        {
            if (FaceCounts.ContainsKey(key))
            {
                GaveUp = true;
                return;
            }

            ShapeKeys.Add(key);
            DocumentCaptureValidator.FindDuplicateKeys(element, typeof(GeometryBlob), $"$['{GeometryName}']['{key}']", ShapeDuplicates);
            var shape = element.Deserialize<GeometryBlob>(CanonicalJson.Options.DeserializeOptions);
            FaceCounts.Add(key, DocumentCaptureValidator.Context.FacesOf(shape));
            Uses.AddShape(shape);
            if (shape is null) return;
            Shapes++;
            if (shape.IsSummaryOnly()) Summaries++;
        }
    }

    private sealed class ChecksPass : Pass
    {
        private readonly DocumentCaptureValidator.Context _nodeContext;
        private readonly DocumentCaptureValidator.Context _shapeContext;

        public ChecksPass(KeysPass keys)
        {
            _nodeContext = new DocumentCaptureValidator.Context(keys.HasNode, keys.FaceCounts.ContainsKey, Faces, NodeProblems);
            _shapeContext = new DocumentCaptureValidator.Context(keys.HasNode, keys.FaceCounts.ContainsKey, Faces, ShapeProblems);

            int? Faces(string key) => keys.FaceCounts.TryGetValue(key, out var count) ? count : null;
        }

        public List<string> NodeProblems { get; } = new();
        public List<string> ShapeProblems { get; } = new();

        public override void Node(string key, JsonElement element) =>
            DocumentCaptureValidator.CheckNode(key, element.Deserialize<Node>(CanonicalJson.Options.DeserializeOptions), _nodeContext);

        public override void Shape(string key, JsonElement element) =>
            DocumentCaptureValidator.CheckShape(key, element.Deserialize<GeometryBlob>(CanonicalJson.Options.DeserializeOptions), _shapeContext);
    }

    /// <summary>The top level of a capture: the two maps handed to the pass an entry at a time, the rest kept as it is.</summary>
    private sealed class Envelope
    {
        public List<string> Seen { get; } = new();
        public Dictionary<string, JsonElement> Small { get; } = new(StringComparer.Ordinal);
        public bool GaveUp { get; private set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }

        [JsonPropertyName("capturedUtc")] public JsonElement CapturedUtc { get => default; set => Keep("capturedUtc", value); }
        [JsonPropertyName("coverage")] public JsonElement Coverage { get => default; set => Keep("coverage", value); }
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

        private void Keep(string name, JsonElement value)
        {
            if (!See(name)) return;
            Small[name] = value.Clone();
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

    private sealed class NodeMap : EntryMap
    {
        protected override void Visit(Pass pass, string key, JsonElement value) => pass.Node(key, value);
    }

    private sealed class ShapeMap : EntryMap
    {
        protected override void Visit(Pass pass, string key, JsonElement value) => pass.Shape(key, value);
    }

    /// <summary>
    /// A map that keeps nothing: each entry the serializer adds goes to the pass. The serializer reads a map an entry
    /// at a time from a stream, so only one entry is in memory.
    /// </summary>
    private abstract class EntryMap : IDictionary<string, JsonElement>
    {
        private readonly Pass _pass = _current ?? throw new InvalidOperationException("No validation pass is running.");

        protected abstract void Visit(Pass pass, string key, JsonElement value);

        public JsonElement this[string key]
        {
            get => throw new NotSupportedException();
            set => Visit(_pass, key, value);
        }

        public void Add(string key, JsonElement value) => Visit(_pass, key, value);

        public void Add(KeyValuePair<string, JsonElement> item) => Visit(_pass, item.Key, item.Value);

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
    /// Passes bytes through, refusing what <see cref="CanonicalJson.ReadText"/> would read otherwise: a byte-order mark,
    /// which it drops, and bytes that are not UTF-8, which it refuses.
    /// </summary>
    private sealed class Utf8CheckingStream : Stream
    {
        private readonly Stream _inner;
        private readonly Decoder _decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetDecoder();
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

            for (var i = 0; i < read && _position + i < _head.Length; i++)
                _head[_position + i] = buffer[offset + i];
            if (_position < _head.Length && _position + read >= _head.Length
                && _head[0] == 0xEF && _head[1] == 0xBB && _head[2] == 0xBF)
            {
                throw new InvalidDataException("The file starts with a byte-order mark.");
            }

            if (_chars.Length < read) _chars = new char[read];
            _decoder.Convert(buffer, offset, read, _chars, 0, _chars.Length, flush: false, out _, out _, out _);
            _position += read;
            return read;
        }

        private readonly byte[] _head = new byte[3];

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
