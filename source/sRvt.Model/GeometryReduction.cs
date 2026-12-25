// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Serialization;

namespace sRvt;

/// <summary>Takes the geometry of a finished capture down to a lower level (docs/FORMAT.md, "scope").</summary>
public static class GeometryReduction
{
    /// <summary>The shape without what it is made of. It stays under the key of the whole shape.</summary>
    public static GeometryBlob Summary(GeometryBlob shape)
    {
        if (shape is null) throw new ArgumentNullException(nameof(shape));
        return new GeometryBlob { Summary = shape.Summary };
    }

    /// <summary>
    /// The placements for shapes that are only a summary. A list with a material for each face is left empty,
    /// because the faces are not there. One entry, for every face, stays.
    /// </summary>
    public static NodeGeometry Summary(NodeGeometry geometry)
    {
        if (geometry is null) throw new ArgumentNullException(nameof(geometry));

        return new NodeGeometry
        {
            Box = geometry.Box,
            Shapes = GeometryHasher.Order(geometry.Shapes.Select(s => new PlacedShape
            {
                Shape = s.Shape,
                Placement = s.Placement,
                PlacementHash = s.PlacementHash,
                FaceMaterials = s.FaceMaterials is { Count: > 1 } ? new List<string?>() : s.FaceMaterials
            }))
        };
    }

    /// <summary>How much geometry a valid capture holds: what its scope says, or without a scope what is there.</summary>
    public static GeometryLevel LevelOf(DocumentCapture capture)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));

        foreach (var level in new[] { GeometryLevel.None, GeometryLevel.Summary, GeometryLevel.Full })
        {
            if (capture.Scope?.Geometry == GeometryLevels.Name(level)) return level;
        }

        if (!(capture.Geometry?.Count > 0)) return GeometryLevel.None;
        return capture.Geometry.Values.All(s => s.IsSummaryOnly()) ? GeometryLevel.Summary : GeometryLevel.Full;
    }

    /// <summary>
    /// The JSON of a capture without the geometry above <paramref name="level"/>. The result says so: in the
    /// scope, and in new entries at the start of the warnings. At the level the capture already has, the text
    /// comes back as it is.
    /// </summary>
    /// <remarks>
    /// Works on the JSON, so that fields this library does not know stay. Those of a shape or a placement that is
    /// left out go with it, because they may be what was to be left out; a warning names them. What is nested
    /// deeper in a shape goes without being named. Nodes that are there only for their geometry stay, with their
    /// class, category, name and type, and <see cref="ClassCoverage.GeometryOnly"/> still counts them.
    /// </remarks>
    /// <param name="json">A capture that <see cref="DocumentCaptureValidator"/> accepts, in any layout.</param>
    /// <param name="capture">What <see cref="DocumentCaptureFile.Parse(string)"/> made of <paramref name="json"/>. Not changed.</param>
    /// <param name="level">Not above <see cref="LevelOf"/>.</param>
    /// <param name="warnings">The entries that were added to the warnings.</param>
    /// <exception cref="NotSupportedException">The capture holds less than <paramref name="level"/>, or a shape has no summary to keep.</exception>
    public static string Reduce(string json, DocumentCapture capture, GeometryLevel level, out List<string> warnings)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        warnings = new List<string>();
        var before = LevelOf(capture);
        if (level == before) return json;
        if (level > before)
        {
            throw new NotSupportedException(
                $"the capture holds geometry '{GeometryLevels.Name(before)}', so '{GeometryLevels.Name(level)}' cannot be made from it.");
        }

        if (level == GeometryLevel.Summary && capture.Geometry.FirstOrDefault(s => s.Value.Summary is null).Key is { } bare)
            throw new NotSupportedException($"shape {bare} has no summary, so the geometry cannot be reduced to one.");

        warnings.Add($"geometry: reduced from '{GeometryLevels.Name(before)}' to '{GeometryLevels.Name(level)}' after the capture. "
                     + "What is missing was left out, not absent from the document.");
        if (capture.Scope is null)
        {
            // True of every capture that sRvt made before there was a scope.
            warnings.Add("scope: not recorded by the capture; allElements false and no selection are assumed.");
        }

        var types = capture.Types is null ? null : TypeUses.Of(WithoutShapes(capture, level)).Needed(capture.Types);
        var added = warnings;
        return JsonDependencies.Guard(() => GeometryReductionWriter.Write(Expanded(json), level, types, added));
    }

    /// <summary>
    /// The text with its values written out in full, as version 1 writes them, so that a shape and a value that names
    /// one can be told apart without the declarations. Version 2 is decoded; it keeps its number, and the save encodes
    /// it again.
    /// </summary>
    private static string Expanded(string json) =>
        DocumentCaptureUpgrader.TryReadProjectVersion(json, out var version) && version >= CaptureCodec.Version
            ? CaptureCodec.DecodeText(json, lenient: false)
            : json;

    /// <summary>As much of the reduced capture as decides which types it uses.</summary>
    private static DocumentCapture WithoutShapes(DocumentCapture capture, GeometryLevel level)
    {
        var rest = new DocumentCapture();
        foreach (var pair in capture.Nodes ?? new Dictionary<string, Node>())
        {
            var node = pair.Value;
            rest.Nodes.Add(pair.Key, new Node
            {
                Class = node.Class,
                Category = node.Category,
                Members = node.Members,
                Parameters = node.Parameters,
                Geometry = level == GeometryLevel.None || node.Geometry is null ? null : Summary(node.Geometry)
            });
        }
        return rest;
    }
}
