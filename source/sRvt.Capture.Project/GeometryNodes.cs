using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Capture.Project;

/// <summary>What reading one element's geometry gave.</summary>
internal sealed class GeometryReading
{
    public GeometryReading(NodeGeometry? node, IReadOnlyDictionary<string, GeometryBlob> blobs, IReadOnlyCollection<string> problems)
    {
        Node = node;
        Blobs = blobs;
        Problems = problems;
    }

    /// <summary>Null when the element has none.</summary>
    public NodeGeometry? Node { get; }

    /// <summary>The shapes <see cref="Node"/> names.</summary>
    public IReadOnlyDictionary<string, GeometryBlob> Blobs { get; }

    /// <summary>What the reader reported, which does not name the element.</summary>
    public IReadOnlyCollection<string> Problems { get; }
}

/// <summary>
/// Puts the geometry of elements into a capture: on the element's node, or on a new one, with equal
/// shapes stored once. Revit-free, so that it is tested headlessly; <see cref="ProjectCapture"/> reads.
/// </summary>
internal sealed class GeometryNodes
{
    /// <summary>In the warning of every element that is not in the capture because it failed.</summary>
    public const string Failed = "not captured, it failed with ";

    private readonly Dictionary<string, Node> _nodes;
    private readonly Dictionary<string, GeometryBlob> _shapes;
    private readonly List<string> _warnings;
    private readonly HashSet<string> _conflicts = new(StringComparer.Ordinal);
    private int _elements, _added, _placed, _problems, _failed;

    public GeometryNodes(Dictionary<string, Node> nodes, Dictionary<string, GeometryBlob> shapes, List<string> warnings)
    {
        _nodes = nodes;
        _shapes = shapes;
        _warnings = warnings;
    }

    /// <summary>
    /// Add one element. Nothing is thrown for one that fails: a warning names it, and the capture has
    /// neither its geometry nor a new node for it.
    /// </summary>
    /// <param name="readKey">Reads the element's node key.</param>
    /// <param name="read">Reads its geometry.</param>
    /// <param name="create">Makes its node. Called only when it has geometry and no node yet.</param>
    /// <returns>Whether a node was added.</returns>
    public bool Add(Func<string> readKey, Func<GeometryReading> read, Func<Node> create)
    {
        string? key = null;
        try
        {
            key = readKey();
            var reading = read();
            foreach (var problem in reading.Problems)
            {
                _problems++;
                Warn(key, problem);
            }

            if (reading.Node is null)
                return false;

            var isNew = !_nodes.TryGetValue(key, out var node);
            node ??= create();
            var blobs = reading.Blobs.Select(b => new KeyValuePair<string, GeometryBlob>(b.Key, Choose(b.Key, b.Value))).ToList();

            // Nothing below can fail, so an element is recorded whole or not at all.
            node.Geometry = reading.Node;
            foreach (var blob in blobs)
                _shapes[blob.Key] = blob.Value;

            _elements++;
            _placed += reading.Node.Shapes.Count;
            if (!isNew)
                return false;

            _nodes.Add(key, node);
            _added++;
            return true;
        }
        catch (Exception exception)
        {
            // The type only, as everywhere in a capture: messages carry ids and text in the UI's language.
            _failed++;
            var failure = Failed + exception.GetType().FullName + ".";
            if (key is null)
                _warnings.Add("geometry: an element whose UniqueId cannot be read: " + failure);
            else
                Warn(key, failure);
            return false;
        }
    }

    /// <summary>
    /// The blob to store for a key. The key leaves out the triangles a solid falls back on, so two blobs
    /// with one key can differ in them. That is a warning, as one of the two elements gets the other's.
    /// Of the blobs that arrive here, it is always the one whose text sorts first, also among blobs that
    /// count as the same. The reader returns the first record it made for a key where it can, so digits
    /// below the key's rounding can still depend on the order of the elements. So can the warning, which
    /// has a tolerance, when a third blob lies between two that differ.
    /// </summary>
    private GeometryBlob Choose(string key, GeometryBlob blob)
    {
        if (!_shapes.TryGetValue(key, out var stored))
            return blob;
        if (ReferenceEquals(stored, blob))
            return stored;

        if (!stored.Solids.Zip(blob.Solids, (a, b) => SameTriangles(a.Fallback, b.Fallback)).All(same => same) && _conflicts.Add(key))
            _warnings.Add($"geometry: shape {key} has other triangles in some elements than in others, though its key is the same; one set is stored for all.");
        return string.CompareOrdinal(CanonicalJson.Serialize(blob), CanonicalJson.Serialize(stored)) < 0 ? blob : stored;
    }

    /// <summary>By their corners: noise decides which triangles share a vertex.</summary>
    private static bool SameTriangles(MeshDef? a, MeshDef? b) => a is null || b is null
        ? ReferenceEquals(a, b)
        : GeometryChanges.SameShape(new GeometryBlob { Meshes = { a } }, new GeometryBlob { Meshes = { b } });

    /// <summary>One line of counts for the warnings.</summary>
    public string Summary() =>
        $"geometry: {_elements} elements, {_added} of them outside the roots, whose nodes carry class, category, name, type and geometry only; " +
        $"{_placed} placed shapes, {_shapes.Count} distinct; {_problems} problems reported by the reader; {_failed} elements failed.";

    private void Warn(string key, string text) => _warnings.Add($"node {key}: geometry: {text}");
}
