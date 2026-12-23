// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// A capture whose nodes are in a <see cref="NodeSpool"/>: the envelope, the geometry and the rest in memory,
/// the nodes perhaps on disk. Writes the same bytes as <see cref="DocumentCaptureFile.Write(DocumentCapture, Stream, CaptureLayout)"/>
/// of the whole capture.
/// </summary>
/// <remarks>
/// <b>Key order.</b> The properties of the envelope are written in key order, as always, and the nodes, in
/// <c>tables</c> and <c>nodes</c>, by sorting the keys of the spool by class and key and reading each node back
/// from it. A node whose geometry came after it was added gets it at that moment, in its place among the node's
/// properties. Only the keys and classes are sorted in memory.
/// </remarks>
public sealed class SpooledCapture : IDisposable
{
    /// <param name="envelope">Everything but the nodes. Its <see cref="DocumentCapture.Nodes"/> must be empty; the spool takes over.</param>
    /// <param name="nodes">The nodes. Disposed with this.</param>
    public SpooledCapture(DocumentCapture envelope, NodeSpool nodes)
    {
        if (envelope is null) throw new ArgumentNullException(nameof(envelope));
        if (nodes is null) throw new ArgumentNullException(nameof(nodes));
        if (envelope.Nodes is { Count: > 0 })
            throw new ArgumentException("The envelope has nodes of its own; they belong in the spool.", nameof(envelope));

        envelope.Nodes ??= new Dictionary<string, Node>(StringComparer.Ordinal);
        Envelope = envelope;
        Nodes = nodes;
    }

    /// <summary>The capture without its nodes.</summary>
    public DocumentCapture Envelope { get; }

    public NodeSpool Nodes { get; }

    /// <summary>A capture that is already whole, with its nodes put into a spool. <paramref name="capture"/> is not changed.</summary>
    /// <param name="capture">The capture.</param>
    /// <param name="nodes">An empty spool for the nodes. Null for a new one in memory.</param>
    public static SpooledCapture Of(DocumentCapture capture, NodeSpool? nodes = null)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));

        var spool = nodes ?? NodeSpool.InMemory();
        if (spool.Count > 0) throw new ArgumentException("The spool must be empty.", nameof(nodes));
        foreach (var pair in capture.Nodes ?? new Dictionary<string, Node>())
            spool.Add(pair.Key, pair.Value);
        return new SpooledCapture(WithNodes(capture, new Dictionary<string, Node>(StringComparer.Ordinal)), spool);
    }

    /// <summary>
    /// Write version 2 as <see cref="DocumentCaptureFile.Write(DocumentCapture, Stream, CaptureLayout)"/> would write
    /// <see cref="ToCapture"/>, reading the nodes twice: once for the declarations and once to write them. The stream is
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
                CaptureWriter.WriteModel(Envelope, Nodes.Entries, destination, layout, Nodes.Directory);
            else
                CaptureWriter.WriteModel(Envelope, Nodes.Read(sorted: false), destination, layout);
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
    /// The whole capture, a new envelope with the nodes. From a spool on disk every node is read back, which
    /// takes the memory the spool saved.
    /// </summary>
    public DocumentCapture ToCapture() => WithNodes(Envelope, Nodes.ToDictionary());

    public void Dispose() => Nodes.Dispose();

    private static DocumentCapture WithNodes(DocumentCapture capture, Dictionary<string, Node> nodes) => new()
    {
        Kind = capture.Kind,
        SchemaVersion = capture.SchemaVersion,
        Source = capture.Source,
        RevitVersion = capture.RevitVersion,
        CapturedUtc = capture.CapturedUtc,
        ScopeManifestHash = capture.ScopeManifestHash,
        Nodes = nodes,
        Geometry = capture.Geometry,
        Types = capture.Types,
        Coverage = capture.Coverage,
        Scope = capture.Scope,
        Warnings = capture.Warnings
    };
}
