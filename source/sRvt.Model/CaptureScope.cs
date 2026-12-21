// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace sRvt;

/// <summary>What a capture was asked to read (docs/FORMAT.md, "scope").</summary>
public class CaptureScope
{
    /// <summary>
    /// Every element was to be read, types included, except what <see cref="CaptureCoverage.NotCaptured"/>
    /// names. False when only the areas of the scope manifest were.
    /// </summary>
    public bool AllElements { get; set; }

    /// <summary>One of <see cref="GeometryLevels"/>.</summary>
    public string? Geometry { get; set; }

    /// <summary>
    /// False when no shape was rebuilt from its record to test it: a <see cref="BRepDef"/> without
    /// <see cref="BRepDef.Fallback"/> is then untested, and may not rebuild. Null, absent from the file, when
    /// every shape was tested, as in every capture made before this field: then a B-rep without triangles did
    /// rebuild. Never true. Written only with geometry <see cref="GeometryLevels.Full"/>.
    /// </summary>
    public bool? RebuildTested { get; set; }

    /// <summary>What the elements were narrowed to. Null when they were not.</summary>
    public ScopeSelection? Selection { get; set; }
}

/// <summary>
/// Narrows a capture. An element is selected when it matches every list that is given; it matches a list
/// when it matches one entry of it.
/// </summary>
public class ScopeSelection
{
    /// <summary>Classes, derived ones included: a name in <c>Autodesk.Revit.DB</c> or a full name.</summary>
    public List<string>? Classes { get; set; }

    /// <summary><c>BuiltInCategory</c> member names. An element matches by its own category, not by the parent of it.</summary>
    public List<string>? Categories { get; set; }

    /// <summary>UniqueIds of views. A view matches itself and what is visible in it, which is never a type.</summary>
    public List<string>? Views { get; set; }

    public List<string>? UniqueIds { get; set; }

    /// <summary>The lists that are given, by their names in the file.</summary>
    public IEnumerable<KeyValuePair<string, List<string>>> Given() =>
        new[]
            {
                new KeyValuePair<string, List<string>?>("classes", Classes),
                new KeyValuePair<string, List<string>?>("categories", Categories),
                new KeyValuePair<string, List<string>?>("views", Views),
                new KeyValuePair<string, List<string>?>("uniqueIds", UniqueIds)
            }
            .Where(l => l.Value is not null)
            .Select(l => new KeyValuePair<string, List<string>>(l.Key, l.Value!));

    /// <summary>What makes this no selection, each as a sentence after the name of the place.</summary>
    public IEnumerable<string> Problems()
    {
        if (!Given().Any())
            yield return "selection has no list.";
        foreach (var list in Given())
        {
            if (list.Value.Count == 0)
                yield return $"selection.{list.Key} is empty, which would select nothing.";
            else if (list.Value.Any(string.IsNullOrWhiteSpace))
                yield return $"selection.{list.Key} has an entry without a name.";
        }
    }
}

/// <summary>How much of the geometry a capture holds. Wire format: never rename one.</summary>
public static class GeometryLevels
{
    /// <summary>No placements, boxes or shapes.</summary>
    public const string None = "none";

    /// <summary>All but the shapes themselves, of which there are only <see cref="GeometryBlob.Summary"/> and the key.</summary>
    public const string Summary = "summary";

    public const string Full = "full";

    public static string Name(GeometryLevel level) => level switch
    {
        GeometryLevel.None => None,
        GeometryLevel.Summary => Summary,
        _ => Full
    };

    public static bool IsKnown(string? level) => level is None or Summary or Full;
}

/// <summary>The levels of <see cref="GeometryLevels"/>, as a scope manifest asks for them.</summary>
[JsonConverter(typeof(GeometryLevelConverter))]
public enum GeometryLevel
{
    None,
    Summary,
    Full
}

/// <summary>
/// Reads the names of <see cref="GeometryLevels"/>, and <c>true</c> and <c>false</c> for full and none,
/// which were the only ones before. Those two are written as before, so that the hash of a manifest that
/// uses them stays what it was.
/// </summary>
internal sealed class GeometryLevelConverter : JsonConverter<GeometryLevel>
{
    public override GeometryLevel Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.True: return GeometryLevel.Full;
            case JsonTokenType.False: return GeometryLevel.None;
            case JsonTokenType.String:
                var text = reader.GetString();
                foreach (var level in new[] { GeometryLevel.None, GeometryLevel.Summary, GeometryLevel.Full })
                {
                    if (text == GeometryLevels.Name(level)) return level;
                }

                throw new JsonException($"geometry is '{text}'; it is 'none', 'summary', 'full', true or false.");
            default:
                throw new JsonException("geometry is neither a name nor true or false.");
        }
    }

    public override void Write(Utf8JsonWriter writer, GeometryLevel value, JsonSerializerOptions options)
    {
        if (value == GeometryLevel.Summary) writer.WriteStringValue(GeometryLevels.Summary);
        else writer.WriteBooleanValue(value == GeometryLevel.Full);
    }
}
