// Revit-free: compiled into tests/sRvt.Reflection.Tests as well.
using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Geometry;

/// <summary>What reading one element's geometry gave: <see cref="ElementGeometry"/> without its reader.</summary>
public sealed class GeometryReading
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
/// The shape table of one capture, project or family: stores equal shapes once, and reports in the
/// capture's warnings what could not be recorded. Where an element's placements go is the caller's part.
/// </summary>
public sealed class GeometryTable
{
    /// <summary>In the warning of every element that is not in the capture because it failed.</summary>
    public const string Failed = "not captured, it failed with ";

    private readonly string _subject;
    private readonly Dictionary<string, GeometryBlob> _shapes;
    private readonly List<string> _warnings;
    private readonly HashSet<string> _conflicts = new(StringComparer.Ordinal);
    private int _placed, _problems, _failed;

    /// <param name="subject">What a warning calls an element, such as "node".</param>
    /// <param name="shapes">The capture's table, which this fills.</param>
    /// <param name="warnings">The capture's warnings.</param>
    public GeometryTable(string subject, Dictionary<string, GeometryBlob> shapes, List<string> warnings)
    {
        _subject = subject;
        _shapes = shapes;
        _warnings = warnings;
    }

    /// <summary>How many elements were recorded with geometry.</summary>
    public int Elements { get; private set; }

    /// <summary>
    /// Add one element. Nothing is thrown for one that fails: a warning names it, and nothing of it is
    /// recorded.
    /// </summary>
    /// <param name="readKey">Reads the key the warnings name the element by.</param>
    /// <param name="read">Reads its geometry.</param>
    /// <param name="prepare">
    /// Called with the key, only when the element has geometry. It may throw. What it returns puts the
    /// geometry into the capture, and must not throw.
    /// </param>
    public void Add(Func<string> readKey, Func<GeometryReading> read, Func<string, Action<NodeGeometry>> prepare)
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
                return;

            var record = prepare(key);
            var blobs = reading.Blobs.Select(b => new KeyValuePair<string, GeometryBlob>(b.Key, Choose(b.Key, b.Value))).ToList();

            // Nothing below can fail, so an element is recorded whole or not at all.
            record(reading.Node);
            foreach (var blob in blobs)
                _shapes[blob.Key] = blob.Value;

            Elements++;
            _placed += reading.Node.Shapes.Count;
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
    /// <param name="elements">What the line says of the elements, with <see cref="Elements"/>.</param>
    public string Summary(string elements) =>
        $"geometry: {elements}; {_placed} placed shapes, {_shapes.Count} distinct; {_problems} problems reported by the reader; {_failed} elements failed.";

    private void Warn(string key, string text) => _warnings.Add($"{_subject} {key}: geometry: {text}");
}
