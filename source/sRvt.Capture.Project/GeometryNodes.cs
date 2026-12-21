using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Geometry;

namespace sRvt.Capture.Project;

/// <summary>
/// Puts the geometry of elements into a capture: on the element's node, or on a new one. The shapes go
/// to a <see cref="GeometryTable"/>. Revit-free, so that it is tested headlessly;
/// <see cref="ProjectCapture"/> reads.
/// </summary>
internal sealed class GeometryNodes
{
    private readonly NodeSpool _nodes;
    private readonly GeometryTable _table;
    private int _added;

    public GeometryNodes(Dictionary<string, Node> nodes, Dictionary<string, GeometryBlob> shapes, List<string> warnings)
        : this(NodeSpool.InMemory(nodes), shapes, warnings)
    {
    }

    public GeometryNodes(NodeSpool nodes, Dictionary<string, GeometryBlob> shapes, List<string> warnings)
    {
        _nodes = nodes;
        _table = new GeometryTable("node", shapes, warnings);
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
        var before = _added;
        _table.Add(readKey, read, key =>
        {
            var node = _nodes.Contains(key) ? null : create();
            return geometry =>
            {
                if (node is null)
                {
                    _nodes.TrySetGeometry(key, geometry);
                    return;
                }

                node.Geometry = geometry;
                _nodes.Add(key, node);
                _added++;
            };
        });
        return _added != before;
    }

    /// <summary>The shapes without what they are made of (<see cref="GeometryLevels.Summary"/>), under the same keys.</summary>
    public static Dictionary<string, GeometryBlob> Summaries(IReadOnlyDictionary<string, GeometryBlob> blobs)
    {
        var summaries = new Dictionary<string, GeometryBlob>(StringComparer.Ordinal);
        foreach (var pair in blobs)
            summaries.Add(pair.Key, GeometryReduction.Summary(pair.Value));
        return summaries;
    }

    /// <summary>The placements for <see cref="Summaries"/>.</summary>
    public static NodeGeometry? Summarized(NodeGeometry? geometry) =>
        geometry is null ? null : GeometryReduction.Summary(geometry);

    /// <summary>One line of counts for the warnings.</summary>
    public string Summary() => _table.Summary(
        $"{_table.Elements} elements, {_added} of them outside the roots, whose nodes carry class, category, name, type and geometry only");
}
