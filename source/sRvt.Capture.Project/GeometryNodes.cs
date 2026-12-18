using System;
using System.Collections.Generic;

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
    private readonly Dictionary<string, Node> _nodes;
    private readonly Dictionary<string, GeometryBlob> _shapes;
    private readonly List<string> _warnings;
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
    /// <param name="key">The element's node key.</param>
    /// <param name="read">Reads its geometry.</param>
    /// <param name="create">Makes its node. Called only when it has geometry and no node yet.</param>
    /// <returns>Whether a node was added.</returns>
    public bool Add(string key, Func<GeometryReading> read, Func<Node> create)
    {
        try
        {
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

            // Nothing below can fail, so an element is recorded whole or not at all.
            node.Geometry = reading.Node;
            foreach (var blob in reading.Blobs)
            {
                if (!_shapes.ContainsKey(blob.Key))
                    _shapes.Add(blob.Key, blob.Value);
            }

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
            Warn(key, "not captured, it failed with " + exception.GetType().FullName + ".");
            return false;
        }
    }

    /// <summary>One line of counts for the warnings.</summary>
    public string Summary() =>
        $"geometry: {_elements} elements, {_added} of them outside the roots, whose nodes carry class, category, name, type and geometry only; " +
        $"{_placed} placed shapes, {_shapes.Count} distinct; {_problems} problems reported by the reader; {_failed} elements failed.";

    private void Warn(string key, string text) => _warnings.Add($"node {key}: geometry: {text}");
}
