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

    /// <summary>
    /// True when Revit's warnings were asked for: they are the member <c>GetWarnings</c> of the node <c>Document</c>.
    /// Null, absent from the file, when they were not, which says nothing about whether the model has any. Never
    /// false; so are the three below.
    /// </summary>
    public bool? RevitWarnings { get; set; }

    /// <summary>True when the elements that each view shows were asked for. No capture holds them yet, and one that was asked says so in its warnings.</summary>
    public bool? ViewElements { get; set; }

    /// <summary>True when the overrides of single elements in views were asked for. No capture holds them yet, and one that was asked says so in its warnings.</summary>
    public bool? ElementOverrides { get; set; }

    /// <summary>True when the cells of schedules were asked for. No capture holds them yet, and one that was asked says so in its warnings.</summary>
    public bool? ScheduleCells { get; set; }

    /// <summary>What the elements were narrowed to. Null when they were not.</summary>
    public ScopeSelection? Selection { get; set; }

    /// <summary>The optional reads that were asked for, by their names in the file, each with its value.</summary>
    internal IEnumerable<KeyValuePair<string, bool?>> Switches() => new[]
    {
        new KeyValuePair<string, bool?>("revitWarnings", RevitWarnings),
        new KeyValuePair<string, bool?>("viewElements", ViewElements),
        new KeyValuePair<string, bool?>("elementOverrides", ElementOverrides),
        new KeyValuePair<string, bool?>("scheduleCells", ScheduleCells)
    };

    /// <summary>The names of the optional reads that were asked for, as in the file.</summary>
    public IEnumerable<string> AskedFor() => Switches().Where(s => s.Value == true).Select(s => s.Key);

    /// <summary>
    /// How many levels of elements were added to the selected ones because they define them, such as types, levels and
    /// hosts. Null: none were. The count is 1 or more.
    /// </summary>
    public int? DrillDepth { get; set; }

    /// <summary>False when the members of elements were not read, except <c>GetTypeId</c>. Null when they were. Never true.</summary>
    public bool? Members { get; set; }

    /// <summary>False when the parameters of elements were not read. Null when they were. Never true.</summary>
    public bool? Parameters { get; set; }

    /// <summary>
    /// How the file was fetched from another capture, which makes it a slice: <see cref="Selection"/> lists its full
    /// nodes and every other node is a stub. Null for a capture of a model (docs/FORMAT.md, "A fetched slice").
    /// </summary>
    public FetchRecord? Fetched { get; set; }
}

/// <summary>
/// What <c>CaptureFetch.Fetch</c> took, as the slice it writes records it. The starts and the classes stopped at are in
/// the slice's <c>fetched:</c> warning; this is what a reader decides by.
/// </summary>
public class FetchRecord
{
    /// <summary><c>uses</c>, <c>usedby</c> or <c>both</c>.</summary>
    public string? Direction { get; set; }

    /// <summary>The most steps from a start. Null: no limit.</summary>
    public int? Depth { get; set; }

    /// <summary>The most full nodes. Null: no limit.</summary>
    public int? Limit { get; set; }

    /// <summary>The step at which the limit cut the walk. Null: it did not.</summary>
    public int? CutAtDepth { get; set; }

    /// <summary>The SHA-256 of the file fetched from, lowercase hex. Null: not recorded.</summary>
    public string? SourceSha256 { get; set; }

    /// <summary>True when what was fetched from was itself a fetched slice. Null otherwise.</summary>
    public bool? FromSlice { get; set; }

    /// <summary>Whether <paramref name="text"/> is a SHA-256 as <see cref="SourceSha256"/> holds one: 64 lowercase hexadecimal digits.</summary>
    internal static bool IsSha256(string text)
    {
        if (text.Length != 64) return false;
        foreach (var c in text)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f'))) return false;
        }

        return true;
    }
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
