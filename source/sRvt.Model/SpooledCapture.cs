// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// A capture whose nodes are in a <see cref="NodeSpool"/>, perhaps on disk, and the rest in memory. Its shapes are in the
/// spool too or in the envelope, never in both. Writes the same bytes as <see cref="DocumentCaptureFile.Write(DocumentCapture, Stream, CaptureLayout)"/>
/// of the whole capture.
/// </summary>
/// <remarks>
/// <b>Key order.</b> The properties of the envelope are written in key order, as always, and the nodes, in
/// <c>tables</c> and <c>nodes</c>, by sorting the keys of the spool by class and key and reading each node back
/// from it. A node whose geometry came after it was added gets it at that moment, in its place among the node's
/// properties. Shapes on disk are read back by sorted key the same way. Only the keys and classes are sorted in memory.
/// </remarks>
public sealed class SpooledCapture : IDisposable
{
    /// <param name="envelope">
    /// Everything but the nodes. Its <see cref="DocumentCapture.Nodes"/> must be empty; the spool takes over. When the
    /// spool has shapes, its <see cref="DocumentCapture.Geometry"/> must be empty too, and not null.
    /// </param>
    /// <param name="nodes">The nodes, and the shapes unless the envelope has them. Disposed with this.</param>
    /// <exception cref="ArgumentException">The envelope has nodes, or it and the spool do not agree on where the shapes are.</exception>
    public SpooledCapture(DocumentCapture envelope, NodeSpool nodes)
    {
        if (envelope is null) throw new ArgumentNullException(nameof(envelope));
        if (nodes is null) throw new ArgumentNullException(nameof(nodes));
        if (envelope.Nodes is { Count: > 0 })
            throw new ArgumentException("The envelope has nodes of its own; they belong in the spool.", nameof(envelope));
        if (nodes.ShapeCount > 0 && envelope.Geometry is not { Count: 0 })
            throw new ArgumentException(ShapesInTwoPlaces, nameof(envelope));

        envelope.Nodes ??= new Dictionary<string, Node>(StringComparer.Ordinal);
        Envelope = envelope;
        Nodes = nodes;
    }

    private const string ShapesInTwoPlaces = "The spool has shapes, so the geometry of the envelope must be there and empty.";

    /// <summary>The capture without its nodes, and without its shapes when they are in the spool: see <see cref="Shape"/>.</summary>
    public DocumentCapture Envelope { get; }

    public NodeSpool Nodes { get; }

    /// <summary>How many shapes there are, wherever they are.</summary>
    public int ShapeCount => ShapesInSpool ? Nodes.ShapeCount : Envelope.Geometry?.Count ?? 0;

    /// <summary>The shape of <paramref name="key"/>, wherever it is, or null when there is none.</summary>
    public GeometryBlob? Shape(string key) =>
        ShapesInSpool ? Nodes.Shape(key)
        : Envelope.Geometry is { } shapes && shapes.TryGetValue(key, out var shape) ? shape
        : null;

    /// <summary>The envelope can change after the constructor looked at it, and shapes in both would lose some in silence.</summary>
    private bool ShapesInSpool =>
        Nodes.ShapeCount > 0 && (Envelope.Geometry is { Count: 0 } ? true : throw new InvalidOperationException(ShapesInTwoPlaces));

    /// <summary>
    /// A capture that is already whole, with its nodes put into a spool, and its shapes too when the spool is on disk; in
    /// memory they stay in the envelope. <paramref name="capture"/> is not changed.
    /// </summary>
    /// <param name="capture">The capture.</param>
    /// <param name="nodes">An empty spool. Null for a new one in memory.</param>
    public static SpooledCapture Of(DocumentCapture capture, NodeSpool? nodes = null)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));

        var spool = nodes ?? NodeSpool.InMemory();
        if (spool.Count > 0 || spool.ShapeCount > 0) throw new ArgumentException("The spool must be empty.", nameof(nodes));
        foreach (var pair in capture.Nodes ?? new Dictionary<string, Node>())
            spool.Add(pair.Key, pair.Value);

        var geometry = capture.Geometry;
        if (spool.IsOnDisk && geometry is { Count: > 0 })
        {
            spool.PrepareShapes(geometry)();
            geometry = new Dictionary<string, GeometryBlob>(StringComparer.Ordinal);
        }

        return new SpooledCapture(With(capture, new Dictionary<string, Node>(StringComparer.Ordinal), geometry), spool);
    }

    /// <summary>
    /// Write version 2 as <see cref="DocumentCaptureFile.Write(DocumentCapture, Stream, CaptureLayout)"/> would write
    /// <see cref="ToCapture"/>, reading the nodes and shapes twice: once for the declarations and once to write them. The stream is
    /// left open.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="DocumentCaptureFile.Write(DocumentCapture, string)"/>.</exception>
    /// <exception cref="JsonException">As <see cref="DocumentCaptureFile.Write(DocumentCapture, string)"/>.</exception>
    public void Write(Stream destination, CaptureLayout layout)
    {
        if (destination is null) throw new ArgumentNullException(nameof(destination));
        DocumentCaptureFile.RequireCurrent(Envelope);
        destination = CaptureLimits.CheckedForWriting(destination);

        if (Nodes.HasOddKeys || CaptureWriter.HasOddKeys(Envelope.Geometry?.Keys))
        {
            DocumentCaptureFile.Write(ToCapture(), destination, layout);
            return;
        }

        JsonDependencies.Guard(() =>
        {
            if (Nodes.IsOnDisk)
                CaptureWriter.WriteModel(Envelope, Nodes.Entries, ShapesInSpool ? Nodes.ShapeEntries : null, destination, layout, Nodes.Directory);
            else
                CaptureWriter.WriteModel(ToCapture(), Nodes.Read(sorted: false), destination, layout);
            return true;
        });
    }

    /// <summary>As <see cref="DocumentCaptureFile.Save(DocumentCapture, string)"/>: the line layout, zipped for a path ending in <c>.gz</c>, a package for <c>.zip</c>.</summary>
    public void Save(string path)
    {
        DocumentCaptureFile.RequireCurrent(Envelope);
        CanonicalJson.WriteCaptureFile(path, destination => Write(destination, CaptureLayout.Lines));
    }

    /// <summary>
    /// The whole capture, a new envelope with the nodes and shapes. From a spool on disk every one is read back, which
    /// takes the memory the spool saved.
    /// </summary>
    public DocumentCapture ToCapture() =>
        With(Envelope, Nodes.ToDictionary(), ShapesInSpool ? Nodes.ShapesToDictionary() : Envelope.Geometry);

    public void Dispose() => Nodes.Dispose();

    private static DocumentCapture With(DocumentCapture capture, Dictionary<string, Node> nodes, Dictionary<string, GeometryBlob> geometry) => new()
    {
        Kind = capture.Kind,
        SchemaVersion = capture.SchemaVersion,
        Source = capture.Source,
        RevitVersion = capture.RevitVersion,
        CapturedUtc = capture.CapturedUtc,
        ScopeManifestHash = capture.ScopeManifestHash,
        Nodes = nodes,
        Geometry = geometry,
        Types = capture.Types,
        Coverage = capture.Coverage,
        Scope = capture.Scope,
        Warnings = capture.Warnings
    };
}
