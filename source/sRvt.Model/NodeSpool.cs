// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// The nodes of a capture while it is made: in memory, or each written to a temporary file as it comes, so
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
/// </remarks>
public sealed class NodeSpool : IDisposable
{
    /// <summary>The JSON name of <see cref="Node.Geometry"/>.</summary>
    private const string GeometryName = "geometry";

    private readonly Dictionary<string, Node>? _memory;
    private readonly Dictionary<string, Entry>? _entries;
    private readonly Dictionary<string, string> _classes = new(StringComparer.Ordinal);
    private readonly string? _directory;
    private FileStream? _file;
    private long _length;
    private byte[] _buffer = new byte[1 << 16];
    private bool _disposed;

    private NodeSpool(Dictionary<string, Node>? memory, string? directory)
    {
        if (memory is null)
            _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        else
            _memory = memory;
        _directory = directory;

        foreach (var pair in _memory ?? new Dictionary<string, Node>())
        {
            if (pair.Value?.Stub == true) StubCount++;
            if (CanonicalJsonStreamWriter.HasLoneSurrogate(pair.Key) || CanonicalJsonStreamWriter.HasLoneSurrogate(pair.Value?.Class ?? ""))
                HasOddKeys = true;
        }
    }

    /// <summary>A spool that holds the nodes as they are. <see cref="SpooledCapture.ToCapture"/> then costs nothing.</summary>
    /// <param name="nodes">The map to hold them in, which may have nodes already. Null for a new one.</param>
    public static NodeSpool InMemory(Dictionary<string, Node>? nodes = null) =>
        new(nodes ?? new Dictionary<string, Node>(StringComparer.Ordinal), null);

    /// <summary>A spool that writes each node to a temporary file.</summary>
    /// <param name="directory">Where the file goes. Null for the user's temporary folder.</param>
    public static NodeSpool OnDisk(string? directory = null) => new(null, directory);

    public bool IsOnDisk => _entries is not null;

    public int Count => _memory?.Count ?? _entries!.Count;

    /// <summary>How many of the nodes are stubs (<see cref="Node.Stub"/> true).</summary>
    public int StubCount { get; private set; }

    /// <summary>Whether a key cannot be sorted as it is written, which <see cref="SpooledCapture"/> then works around.</summary>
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
                (entry.Offset, entry.Length) = Append(Convert(node, typeof(Node), CanonicalJsonStreamWriter.EntryOptions));
            }
            finally
            {
                node.Geometry = geometry;
            }

            if (geometry is not null)
                (entry.GeometryOffset, entry.GeometryLength) = Append(Convert(geometry, typeof(NodeGeometry), CanonicalJsonStreamWriter.EntryPropertyOptions));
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
        if (geometry is null)
            entry.GeometryOffset = -1;
        else
            (entry.GeometryOffset, entry.GeometryLength) = Append(Convert(geometry, typeof(NodeGeometry), CanonicalJsonStreamWriter.EntryPropertyOptions));
        return true;
    }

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
        var node = Read<Node>(entry.Offset, entry.Length);
        if (entry.GeometryOffset >= 0)
            node.Geometry = Read<NodeGeometry>(entry.GeometryOffset, entry.GeometryLength);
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
            using var node = Parse(entry.Offset, entry.Length);
            if (entry.GeometryOffset < 0)
            {
                CanonicalJsonStreamWriter.WriteSorted(writer, node.RootElement);
                continue;
            }

            using var geometry = Parse(entry.GeometryOffset, entry.GeometryLength);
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
            var key = pair.Key;
            ThrowIfDisposed();
            var entry = _entries[key];
            var node = Parse(entry.Offset, entry.Length);
            yield return new NodeEntry(key, node, entry.GeometryOffset < 0 ? null : Parse(entry.GeometryOffset, entry.GeometryLength));
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _file?.Dispose();
        _file = null;

        // Nodes in memory may be a capture's by now (ToCapture), so they are left as they are.
        _entries?.Clear();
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

    private static byte[] Convert(object value, Type type, JsonSerializerOptions options) =>
        JsonDependencies.Guard(() => CaptureLimits.Serializing(() => JsonSerializer.SerializeToUtf8Bytes(value, type, options)));

    private (long Offset, int Length) Append(byte[] bytes)
    {
        _file ??= new FileStream(
            Path.Combine(_directory ?? Path.GetTempPath(), "sRvt-" + Guid.NewGuid().ToString("N") + ".nodes"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);

        if (_file.Position != _length)
            _file.Position = _length;
        var offset = _length;
        _file.Write(bytes, 0, bytes.Length);
        _length += bytes.Length;
        return (offset, bytes.Length);
    }

    private MemoryStream Bytes(long offset, int length)
    {
        if (_buffer.Length < length)
            _buffer = new byte[Math.Max(length, _buffer.Length * 2)];

        _file!.Position = offset;
        var read = 0;
        while (read < length)
        {
            var n = _file.Read(_buffer, read, length - read);
            if (n == 0) throw new EndOfStreamException("The node spool is shorter than it should be.");
            read += n;
        }

        return new MemoryStream(_buffer, 0, length, writable: false);
    }

    private JsonDocument Parse(long offset, int length)
    {
        using var bytes = Bytes(offset, length);
        return JsonDocument.Parse(bytes);
    }

    private T Read<T>(long offset, int length)
    {
        using var bytes = Bytes(offset, length);
        return JsonSerializer.Deserialize<T>(bytes, CanonicalJson.Options.DeserializeOptions)
               ?? throw new JsonException("The node spool holds a null.");
    }

    private sealed class Entry
    {
        public long Offset;
        public int Length;
        public long GeometryOffset = -1;
        public int GeometryLength;
        public string? Class;
        public bool Stub;
    }
}
