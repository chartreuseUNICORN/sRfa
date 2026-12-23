// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// The nodes and shapes of a capture while it is made: in memory, or each written to a temporary file as it comes, so
/// that a large capture does not hold its graph. <see cref="SpooledCapture"/> writes them out a table at a time.
/// </summary>
/// <remarks>
/// <para>
/// <b>On disk, a node is converted to JSON when it is added</b>, as canonical JSON would convert it, and its
/// geometry apart from it. What stays in memory is its key, its class, whether it is a stub, and where its
/// text is: some 200 bytes a node. The file is deleted when the spool is disposed, or by the system when the
/// process ends without that. Nobody else can open it meanwhile.
/// </para>
/// <para>
/// <b>A node does not change once added</b>, except for its geometry, which may come later
/// (<see cref="TrySetGeometry"/>). On disk, a change to a node object after <see cref="Add"/> is not seen.
/// </para>
/// <para>
/// <b>Shapes</b> (<see cref="DocumentCapture.Geometry"/>) go to the same place as the nodes, on disk to the same file.
/// They are put in two steps, <see cref="PrepareShapes"/>, so that a caller can record an element whole or not at all.
/// </para>
/// <para>
/// A temporary file that cannot be made, written or read back throws a <see cref="SpoolFileException"/> from any member.
/// </para>
/// </remarks>
public sealed class NodeSpool : IDisposable
{
    /// <summary>The JSON name of <see cref="Node.Geometry"/>.</summary>
    private const string GeometryName = "geometry";

    private readonly Dictionary<string, Node>? _memory;
    private readonly Dictionary<string, GeometryBlob>? _shapes;
    private readonly Dictionary<string, Entry>? _entries;
    private readonly Dictionary<string, SpoolPlace>? _shapePlaces;
    private readonly Dictionary<string, string> _classes = new(StringComparer.Ordinal);
    private readonly JsonSpool? _file;
    private bool _disposed;

    private NodeSpool(string? directory)
    {
        Directory = directory;
        _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        _shapePlaces = new Dictionary<string, SpoolPlace>(StringComparer.Ordinal);
        _file = new JsonSpool(directory);
    }

    private NodeSpool(Dictionary<string, Node> nodes, Dictionary<string, GeometryBlob> shapes)
    {
        _memory = nodes;
        _shapes = shapes;
        HasOddKeys = CaptureWriter.HasOddKeys(shapes.Keys);
        foreach (var pair in nodes)
        {
            if (pair.Value?.Stub == true) StubCount++;
            if (CanonicalJsonStreamWriter.HasLoneSurrogate(pair.Key) || CanonicalJsonStreamWriter.HasLoneSurrogate(pair.Value?.Class ?? ""))
                HasOddKeys = true;
        }
    }

    /// <summary>A spool that holds the nodes and shapes as they are. <see cref="SpooledCapture.ToCapture"/> then costs nothing.</summary>
    /// <param name="nodes">The map to hold the nodes in, which may have some already. Null for a new one.</param>
    /// <param name="shapes">The same for the shapes.</param>
    public static NodeSpool InMemory(Dictionary<string, Node>? nodes = null, Dictionary<string, GeometryBlob>? shapes = null) =>
        new(nodes ?? new Dictionary<string, Node>(StringComparer.Ordinal), shapes ?? new Dictionary<string, GeometryBlob>(StringComparer.Ordinal));

    /// <summary>A spool that writes each node and shape to a temporary file.</summary>
    /// <param name="directory">Where the file goes. Null for the user's temporary folder.</param>
    public static NodeSpool OnDisk(string? directory = null) => new(directory);

    public bool IsOnDisk => _entries is not null;

    /// <summary>The folder given for the file, or null.</summary>
    internal string? Directory { get; }

    public int Count => _memory?.Count ?? _entries!.Count;

    /// <summary>How many of the nodes are stubs (<see cref="Node.Stub"/> true).</summary>
    public int StubCount { get; private set; }

    /// <summary>Whether a key of a node or shape, or a class, cannot be sorted as it is written, which <see cref="SpooledCapture"/> then works around.</summary>
    internal bool HasOddKeys { get; private set; }

    public bool Contains(string key) => _memory?.ContainsKey(key) ?? _entries!.ContainsKey(key);

    /// <summary>The keys of the nodes, in no order.</summary>
    public IEnumerable<string> Keys => (IEnumerable<string>?)_memory?.Keys ?? _entries!.Keys;

    /// <exception cref="ArgumentException">A node with the key is there already.</exception>
    public void Add(string key, Node node)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        if (node is null) throw new ArgumentNullException(nameof(node));
        ThrowIfDisposed();

        if (_memory is not null)
        {
            _memory.Add(key, node);
        }
        else
        {
            if (_entries!.ContainsKey(key))
                throw new ArgumentException($"An item with the same key has already been added. Key: {key}", nameof(key));

            var entry = new Entry { Class = Intern(node.Class), Stub = node.Stub == true };
            var geometry = node.Geometry;
            node.Geometry = null;
            try
            {
                entry.Text = Append(node, typeof(Node), CanonicalJsonStreamWriter.EntryOptions);
            }
            finally
            {
                node.Geometry = geometry;
            }

            if (geometry is not null)
                entry.Geometry = Append(geometry, typeof(NodeGeometry), CanonicalJsonStreamWriter.EntryPropertyOptions);
            _entries.Add(key, entry);
        }

        if (node.Stub == true) StubCount++;
        if (CanonicalJsonStreamWriter.HasLoneSurrogate(key) || CanonicalJsonStreamWriter.HasLoneSurrogate(node.Class ?? "")) HasOddKeys = true;
    }

    /// <summary>The node of <paramref name="key"/>, whole, or null when there is none. On disk, read back from the file, a new object each time.</summary>
    public Node? Node(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        ThrowIfDisposed();
        if (_memory is not null) return _memory.TryGetValue(key, out var node) ? node : null;
        return _entries!.TryGetValue(key, out var entry) ? ReadNode(entry) : null;
    }

    /// <summary>Give the node of <paramref name="key"/> its geometry, replacing any it had.</summary>
    /// <returns>False when there is no such node.</returns>
    public bool TrySetGeometry(string key, NodeGeometry? geometry)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        ThrowIfDisposed();

        if (_memory is not null)
        {
            if (!_memory.TryGetValue(key, out var node)) return false;
            node.Geometry = geometry;
            return true;
        }

        if (!_entries!.TryGetValue(key, out var entry)) return false;
        entry.Geometry = geometry is null
            ? null
            : Append(geometry, typeof(NodeGeometry), CanonicalJsonStreamWriter.EntryPropertyOptions);
        return true;
    }

    // ---- shapes ----

    public int ShapeCount => _shapes?.Count ?? _shapePlaces!.Count;

    /// <summary>The keys of the shapes, in no order.</summary>
    public IEnumerable<string> ShapeKeys => (IEnumerable<string>?)_shapes?.Keys ?? _shapePlaces!.Keys;

    public bool ContainsShape(string key) => _shapes?.ContainsKey(key) ?? _shapePlaces!.ContainsKey(key);

    /// <summary>The shape of <paramref name="key"/>, or null when there is none. On disk, read back from the file, a new object each time.</summary>
    public GeometryBlob? Shape(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        ThrowIfDisposed();
        if (_shapes is not null) return _shapes.TryGetValue(key, out var shape) ? shape : null;
        return _shapePlaces!.TryGetValue(key, out var place) ? ReadShape(place) : null;
    }

    /// <summary>
    /// The first of two steps to put shapes in: everything that can fail. On disk they are converted and written to the
    /// file here, but the spool does not have them yet.
    /// </summary>
    /// <returns>
    /// The second step, which cannot fail: the spool has the shapes from then on, each in place of one it had under the
    /// same key. On disk the text of the one replaced stays in the file, unused. Not to be called when the shapes are
    /// not to be kept after all.
    /// </returns>
    /// <exception cref="JsonException">A shape has no JSON, as it nests too deep.</exception>
    /// <exception cref="SpoolFileException">The file could not be written.</exception>
    public Action PrepareShapes(IEnumerable<KeyValuePair<string, GeometryBlob>> shapes)
    {
        if (shapes is null) throw new ArgumentNullException(nameof(shapes));
        ThrowIfDisposed();
        return _shapes is not null
            ? Prepared(_shapes, shapes, shape => shape)
            : Prepared(_shapePlaces!, shapes, shape => Append(shape, typeof(GeometryBlob), CanonicalJsonStreamWriter.EntryOptions));
    }

    private Action Prepared<T>(Dictionary<string, T> kept, IEnumerable<KeyValuePair<string, GeometryBlob>> shapes, Func<GeometryBlob, T> convert)
    {
        var ready = shapes.Select(pair => new KeyValuePair<string, T>(pair.Key, convert(pair.Value))).ToList();
        return () =>
        {
            foreach (var pair in ready)
            {
                kept[pair.Key] = pair.Value;
                if (CanonicalJsonStreamWriter.HasLoneSurrogate(pair.Key)) HasOddKeys = true;
            }
        };
    }

    /// <summary>Every shape. On disk, each is read back from the file.</summary>
    internal Dictionary<string, GeometryBlob> ShapesToDictionary()
    {
        ThrowIfDisposed();
        return _shapes ?? _shapePlaces!.ToDictionary(pair => pair.Key, pair => ReadShape(pair.Value)!, StringComparer.Ordinal);
    }

    /// <summary>
    /// Every shape in ordinal key order as its JSON, read back from the file when it is reached. On disk only. The caller
    /// disposes each document. Nothing may be added meanwhile.
    /// </summary>
    internal IEnumerable<ShapeEntry> ShapeEntries()
    {
        var keys = new List<string>(_shapePlaces!.Keys);
        keys.Sort(string.CompareOrdinal);
        foreach (var key in keys)
        {
            ThrowIfDisposed();
            yield return new ShapeEntry(key, _file!.Parse(_shapePlaces[key]));
        }
    }

    /// <summary>Null for a null, which a capture read from a file can have.</summary>
    private GeometryBlob? ReadShape(SpoolPlace place) => JsonDependencies.Guard(() =>
    {
        using var bytes = _file!.Bytes(place);
        return JsonSerializer.Deserialize<GeometryBlob>(bytes, CanonicalJson.Options.DeserializeOptions);
    });

    // ---- reading the nodes ----

    /// <summary>
    /// Every node in the order added, with its class and <see cref="Node.Stub"/> only when the spool is on
    /// disk. In memory the nodes themselves.
    /// </summary>
    public IEnumerable<KeyValuePair<string, Node>> Outlines()
    {
        ThrowIfDisposed();
        if (_memory is not null)
        {
            foreach (var pair in _memory) yield return pair;
            yield break;
        }

        foreach (var pair in _entries!)
            yield return new KeyValuePair<string, Node>(pair.Key, new Node { Class = pair.Value.Class, Stub = pair.Value.Stub ? true : null });
    }

    /// <summary>
    /// Every node whole, in the order added or in ordinal key order. On disk, each is read back from the file
    /// when it is reached, and is a new object each time. Nothing may be added meanwhile.
    /// </summary>
    public IEnumerable<KeyValuePair<string, Node>> Read(bool sorted)
    {
        ThrowIfDisposed();
        if (_memory is not null)
            return sorted ? _memory.OrderBy(p => p.Key, StringComparer.Ordinal) : _memory;

        var keys = new List<string>(_entries!.Keys);
        if (sorted) keys.Sort(string.CompareOrdinal);
        return keys.Select(key => new KeyValuePair<string, Node>(key, ReadNode(_entries[key])));
    }

    /// <summary>Every node whole, in the order added. On disk, each is read back from the file.</summary>
    internal Dictionary<string, Node> ToDictionary()
    {
        ThrowIfDisposed();
        if (_memory is not null) return _memory;

        var nodes = new Dictionary<string, Node>(_entries!.Count, StringComparer.Ordinal);
        foreach (var pair in Read(sorted: false))
            nodes.Add(pair.Key, pair.Value);
        return nodes;
    }

    private Node ReadNode(Entry entry) => JsonDependencies.Guard(() =>
    {
        ThrowIfDisposed();
        var node = Read<Node>(entry.Text);
        if (entry.Geometry is { } geometry)
            node.Geometry = Read<NodeGeometry>(geometry);
        return node;
    });

    /// <summary>The value of <c>nodes</c>, in key order, as <see cref="CanonicalJson"/> writes it. On disk only.</summary>
    internal void WriteEntries(Utf8JsonWriter writer)
    {
        ThrowIfDisposed();
        var keys = new List<string>(_entries!.Keys);
        keys.Sort(string.CompareOrdinal);

        writer.WriteStartObject();
        foreach (var key in keys)
        {
            var entry = _entries[key];
            writer.WritePropertyName(key);
            using var node = _file!.Parse(entry.Text);
            if (entry.Geometry is not { } place)
            {
                CanonicalJsonStreamWriter.WriteSorted(writer, node.RootElement);
                continue;
            }

            using var geometry = _file.Parse(place);
            CanonicalJsonStreamWriter.WriteSorted(writer, node.RootElement, GeometryName, geometry.RootElement);
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// Every node in <see cref="CaptureWriter.TableOrder"/> as its JSON, and its geometry apart, read back from the file
    /// when it is reached. On disk only. Nothing may be added meanwhile.
    /// </summary>
    internal IEnumerable<NodeEntry> Entries()
    {
        ThrowIfDisposed();
        var order = new List<KeyValuePair<string, string?>>(_entries!.Count);
        foreach (var pair in _entries) order.Add(new KeyValuePair<string, string?>(pair.Key, pair.Value.Class));
        order.Sort(CaptureWriter.TableOrder);
        foreach (var pair in order)
        {
            ThrowIfDisposed();
            var entry = _entries[pair.Key];
            yield return new NodeEntry(pair.Key, pair.Value, _file!.Parse(entry.Text), entry.Geometry is { } geometry ? _file.Parse(geometry) : null);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _file?.Dispose();

        // Nodes and shapes in memory may be a capture's by now (ToCapture), so they are left as they are.
        _entries?.Clear();
        _shapePlaces?.Clear();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NodeSpool));
    }

    /// <summary>Class names repeat a great deal; one string each.</summary>
    private string? Intern(string? name)
    {
        if (name is null) return null;
        if (_classes.TryGetValue(name, out var known)) return known;
        _classes.Add(name, name);
        return name;
    }

    private SpoolPlace Append(object value, Type type, JsonSerializerOptions options) =>
        JsonDependencies.Guard(() => _file!.Add(value, type, options));

    private T Read<T>(SpoolPlace place)
    {
        using var bytes = _file!.Bytes(place);
        return JsonSerializer.Deserialize<T>(bytes, CanonicalJson.Options.DeserializeOptions)
               ?? throw new JsonException("The node spool holds a null.");
    }

    private sealed class Entry
    {
        public SpoolPlace Text;
        public SpoolPlace? Geometry;
        public string? Class;
        public bool Stub;
    }
}
