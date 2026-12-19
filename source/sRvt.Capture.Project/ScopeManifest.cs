using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using sRvt.Serialization;

namespace sRvt.Capture.Project;

/// <summary>
/// The declarative policy of a project capture (docs/PROJECT-CAPTURE-PLAN.md, "Roots are declared
/// by type, not by path" and "Member policy"): which roots, which members are denied for
/// determinism, which collections are unordered, and the budget. The checked-in default is the
/// embedded <c>ScopeManifest.json</c>; <c>ScopeManifest.Wide.json</c> adds every other element to it.
/// </summary>
public sealed class ScopeManifest
{
    public int Version { get; set; } = 1;

    public List<ScopeRoot> Roots { get; set; } = new List<ScopeRoot>();

    /// <summary>
    /// Determinism overlay: entries in the <see cref="sRvt.Reflection.Walker.WalkerOptions.DeterminismDenyList"/>
    /// form (<c>Member</c>, <c>Type.Member</c> or <c>Full.Type.Member</c>).
    /// </summary>
    public List<string> DeterminismDenyList { get; set; } = new List<string>();

    /// <summary><c>DeclaringTypeName.Member</c> whose collection value is unordered.</summary>
    public List<string> UnorderedMembers { get; set; } = new List<string>();

    /// <summary>Collection type names (simple <c>Type.Name</c>) that are unordered wherever reached.</summary>
    public List<string> UnorderedCollectionTypes { get; set; } = new List<string>();

    /// <summary>
    /// The methods that are recorded although their class has no setter for them, each with the reason.
    /// Any other method without one is left out (<see cref="sRvt.Reflection.Walker.WalkerOptions.KeptMethods"/>).
    /// Null, or absent from the file, records every method that reads.
    /// </summary>
    public List<KeptMethod>? KeptMethods { get; set; }

    public ScopeBudget Budget { get; set; } = new ScopeBudget();

    /// <summary>
    /// How much to record of the geometry of every element that has any, beside what <see cref="Roots"/>
    /// select. Full unless the manifest says otherwise.
    /// </summary>
    [JsonConverter(typeof(GeometryLevelConverter))]
    public GeometryLevel Geometry { get; set; } = GeometryLevel.Full;

    /// <summary>Narrows every root that collects elements, and the geometry. Null selects everything.</summary>
    public ScopeSelection? Selection { get; set; }

    /// <summary>
    /// Members that are never read, in groups with the reason (<see cref="sRvt.Reflection.Walker.WalkerOptions.DeniedMembers"/>).
    /// A member is <c>Type.Member</c>, <c>Full.Type.Member</c>, or a name alone for every type. Those
    /// that an object of the capture has are added to <see cref="CaptureCoverage.NotCaptured"/>.
    /// </summary>
    public List<NotCapturedArea>? DeniedMembers { get; set; }

    /// <summary>The elements that the root <see cref="ScopeSources.Elements"/> passes over. A reference to one still gives it a stub.</summary>
    public List<ExcludedElements>? Excluded { get; set; }

    /// <summary>What a capture can never hold, and why. Copied to <see cref="CaptureCoverage.NotCaptured"/>.</summary>
    public List<NotCapturedArea> NotCaptured { get; set; } = new List<NotCapturedArea>();

    /// <summary>The checked-in manifest, embedded in this assembly.</summary>
    public static ScopeManifest LoadDefault() => Parse(Embedded("ScopeManifest.json"));

    /// <summary>
    /// The default manifest with every other element of the document. <c>ScopeManifest.Wide.json</c> holds
    /// only what it adds, so the two cannot drift apart: its lists are appended, its other values replace.
    /// </summary>
    public static ScopeManifest LoadWide()
    {
        var manifest = JsonNode.Parse(Embedded("ScopeManifest.json"))!.AsObject();
        foreach (var added in JsonNode.Parse(Embedded("ScopeManifest.Wide.json"))!.AsObject())
        {
            if (added.Value is JsonArray more && manifest[added.Key] is JsonArray list)
            {
                foreach (var item in more)
                    list.Add(item?.DeepClone());
            }
            else
            {
                manifest[added.Key] = added.Value?.DeepClone();
            }
        }

        return Parse(manifest.ToJsonString());
    }

    private static string Embedded(string name)
    {
        using var stream = typeof(ScopeManifest).Assembly.GetManifestResourceStream("sRvt.Capture.Project." + name)
                           ?? throw new InvalidOperationException(name + " is not embedded.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>What a capture under this manifest says of itself.</summary>
    internal CaptureScope ToScope() => new()
    {
        AllElements = Roots.Any(r => r.Source == ScopeSources.Elements),
        Geometry = GeometryLevelConverter.Text(Geometry),
        Selection = Selection
    };

    /// <summary>A class as this manifest may write it: a name in <c>Autodesk.Revit.DB</c>, or a full name.</summary>
    internal static string FullClassName(string name) => name.Contains(".") ? name : "Autodesk.Revit.DB." + name;

    /// <summary>
    /// Strict: matching is case-insensitive, as in <see cref="CanonicalJson.Deserialize{T}"/>,
    /// but a property that maps to no member fails the load instead of being skipped. A
    /// misspelled <c>categoryParent</c> would otherwise widen its root without a word.
    /// </summary>
    private static readonly JsonSerializerOptions ParseOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>
    /// Read a manifest, rejecting unknown properties, roots that do not name exactly one of
    /// <c>class</c>, <c>category</c> or <c>source</c>, a selection that selects nothing, and entries of
    /// <c>notCaptured</c>, <c>keptMethods</c>, <c>deniedMembers</c> or <c>excluded</c> without a name of
    /// their own and a reason. Throws <see cref="FormatException"/>.
    /// </summary>
    public static ScopeManifest Parse(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        ScopeManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ScopeManifest>(json, ParseOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException("Scope manifest is invalid: " + ex.Message, ex);
        }

        if (manifest is null)
            throw new FormatException("Scope manifest is invalid: the JSON is null.");

        var problems = new List<string>();
        for (var i = 0; i < manifest.Roots.Count; i++)
        {
            var root = manifest.Roots[i];
            if (root is null)
            {
                problems.Add($"roots[{i}] is null.");
                continue;
            }

            var selectors = new List<string>();
            if (root.Class is not null) selectors.Add("class");
            if (root.Category is not null) selectors.Add("category");
            if (root.Source is not null) selectors.Add("source");

            if (selectors.Count != 1)
                problems.Add($"roots[{i}] names {(selectors.Count == 0 ? "none" : string.Join(", ", selectors))} of class, category and source; exactly one is required.");
            else if (root.Source is not null && root.Source is not (ScopeSources.Units or ScopeSources.Categories or ScopeSources.Elements))
                problems.Add($"roots[{i}] has source '{root.Source}'; the sources are '{ScopeSources.Units}', '{ScopeSources.Categories}' and '{ScopeSources.Elements}'.");
            else if (root.Source is not null && root.CategoryParent is not null)
                problems.Add($"roots[{i}] has categoryParent on a source root, which does not use it.");
        }

        var areas = new HashSet<string>(StringComparer.Ordinal);
        if (manifest.NotCaptured is null)
            problems.Add("notCaptured is null.");
        CheckAreas("notCaptured", manifest.NotCaptured, e => e.Area, e => e.Reason, areas, problems);
        CheckAreas("excluded", manifest.Excluded, e => e.Area, e => e.Reason, areas, problems);
        CheckAreas("deniedMembers", manifest.DeniedMembers, e => e.Area, e => e.Reason, areas, problems);

        for (var i = 0; i < (manifest.Excluded?.Count ?? 0); i++)
        {
            if (manifest.Excluded![i] is { } entry && string.IsNullOrWhiteSpace(entry.Class))
                problems.Add($"excluded[{i}] has no class.");
        }

        var denied = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < (manifest.DeniedMembers?.Count ?? 0); i++)
        {
            if (manifest.DeniedMembers![i] is not { } entry) continue;

            if (entry.Members is not { Count: > 0 }) problems.Add($"deniedMembers[{i}] has no members.");
            foreach (var member in entry.Members ?? new List<string>())
            {
                if (string.IsNullOrWhiteSpace(member)) problems.Add($"deniedMembers[{i}] has a member without a name.");
                else if (!denied.Add(member)) problems.Add($"deniedMembers[{i}] repeats member '{member}'.");
            }
        }

        problems.AddRange(manifest.Selection?.Problems() ?? Array.Empty<string>());

        var kept = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < (manifest.KeptMethods?.Count ?? 0); i++)
        {
            if (manifest.KeptMethods![i] is not { } entry)
            {
                problems.Add($"keptMethods[{i}] is null.");
                continue;
            }

            if (entry.Member is not { } member || member.IndexOf('.') <= 0) problems.Add($"keptMethods[{i}] has no member of the form Type.Member.");
            else if (!kept.Add(member)) problems.Add($"keptMethods[{i}] repeats member '{member}'.");
            if (string.IsNullOrWhiteSpace(entry.Reason)) problems.Add($"keptMethods[{i}] has no reason.");
        }

        if (problems.Count > 0)
            throw new FormatException("Scope manifest is invalid: " + string.Join(" ", problems));

        return manifest;
    }

    private static void CheckAreas<T>(string list, List<T>? entries, Func<T, string?> area, Func<T, string?> reason,
        ISet<string> areas, List<string> problems) where T : class
    {
        for (var i = 0; i < (entries?.Count ?? 0); i++)
        {
            if (entries![i] is not { } entry)
            {
                problems.Add($"{list}[{i}] is null.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(area(entry))) problems.Add($"{list}[{i}] has no area.");
            else if (!areas.Add(area(entry)!)) problems.Add($"{list}[{i}] repeats area '{area(entry)}'.");
            if (string.IsNullOrWhiteSpace(reason(entry))) problems.Add($"{list}[{i}] has no reason.");
        }
    }

    /// <summary>Lowercase hex sha256 of this manifest's canonical JSON.</summary>
    public string ComputeHash()
    {
        var bytes = Encoding.UTF8.GetBytes(CanonicalJson.Serialize(this));
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(bytes);
        var text = new StringBuilder(hash.Length * 2);
        foreach (var b in hash)
            text.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        return text.ToString();
    }
}

/// <summary>
/// One root: exactly one of <see cref="Class"/> (a <c>FilteredElementCollector.OfClass</c> type,
/// simple name in <c>Autodesk.Revit.DB</c> or a full name), <see cref="Category"/> (a
/// <c>BuiltInCategory</c> member name) or <see cref="Source"/> (one of <see cref="ScopeSources"/>).
/// </summary>
public sealed class ScopeRoot
{
    /// <summary>The scope-table row this root belongs to, for reporting.</summary>
    public string? Area { get; set; }

    public string? Class { get; set; }

    public string? Category { get; set; }

    public string? Source { get; set; }

    /// <summary>Optional: keep only elements whose category's parent is this <c>BuiltInCategory</c>.</summary>
    public string? CategoryParent { get; set; }

    /// <summary>
    /// A root that may legitimately yield no nodes (a project need not have global parameters or
    /// selection filters). A root that is not optional and yields none fails the capture, as does
    /// any root that throws, optional or not.
    /// </summary>
    public bool Optional { get; set; }

    public override string ToString() =>
        (Class is not null ? "class " + Class + (CategoryParent is null ? "" : " under " + CategoryParent)
         : Category is not null ? "category " + Category
         : "source " + Source)
        + (Optional ? " (optional)" : "");
}

/// <summary>One entry of <see cref="ScopeManifest.KeptMethods"/>.</summary>
public sealed class KeptMethod
{
    /// <summary><c>Type.Member</c> or <c>Full.Type.Member</c>, of the class that declares the method.</summary>
    public string? Member { get; set; }

    public string? Reason { get; set; }
}

public sealed class ScopeBudget
{
    public int MaxDepth { get; set; } = 8;

    public int MaxCollectionSize { get; set; } = 1000;
}

/// <summary>Elements that are not read, and why. They become an area of <see cref="CaptureCoverage.NotCaptured"/>.</summary>
public sealed class ExcludedElements
{
    public string? Area { get; set; }

    /// <summary>The class itself, not those derived from it: a name in <c>Autodesk.Revit.DB</c> or a full name.</summary>
    public string? Class { get; set; }

    /// <summary>Only those of the class that have no category.</summary>
    public bool WithoutCategory { get; set; }

    public string? Reason { get; set; }

    internal bool Matches(string className, Func<bool> hasCategory) =>
        ScopeManifest.FullClassName(Class!) == className && !(WithoutCategory && hasCategory());
}

/// <summary>The levels of <see cref="GeometryLevels"/>.</summary>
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
    public static string Text(GeometryLevel level) => level switch
    {
        GeometryLevel.None => GeometryLevels.None,
        GeometryLevel.Summary => GeometryLevels.Summary,
        _ => GeometryLevels.Full
    };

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
                    if (text == Text(level)) return level;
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

/// <summary>Names of the root sources.</summary>
public static class ScopeSources
{
    public const string Units = "units";
    public const string Categories = "categories";

    /// <summary>Every element, types included, that no root before this one yielded.</summary>
    public const string Elements = "elements";
}
