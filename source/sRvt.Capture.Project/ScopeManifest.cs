using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using sRvt.Serialization;

namespace sRvt.Capture.Project;

/// <summary>
/// The declarative policy of a project capture (docs/PROJECT-CAPTURE-PLAN.md, "Roots are declared
/// by type, not by path" and "Member policy"): which roots, which members are denied for
/// determinism, which collections are unordered, and the budget. The checked-in default is the
/// embedded <c>ScopeManifest.json</c>.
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
    /// Record the geometry of every element that has any, beside what <see cref="Roots"/> select. On
    /// unless the manifest says <c>"geometry": false</c>.
    /// </summary>
    public bool Geometry { get; set; } = true;

    /// <summary>What a capture can never hold, and why. Copied to <see cref="CaptureCoverage.NotCaptured"/>.</summary>
    public List<NotCapturedArea> NotCaptured { get; set; } = new List<NotCapturedArea>();

    /// <summary>The checked-in manifest, embedded in this assembly.</summary>
    public static ScopeManifest LoadDefault()
    {
        var assembly = typeof(ScopeManifest).Assembly;
        using var stream = assembly.GetManifestResourceStream("sRvt.Capture.Project.ScopeManifest.json")
                           ?? throw new InvalidOperationException("ScopeManifest.json is not embedded.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Parse(reader.ReadToEnd());
    }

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
    /// <c>class</c>, <c>category</c> or <c>source</c>, and entries of <c>notCaptured</c> or
    /// <c>keptMethods</c> without a name of their own and a reason. Throws <see cref="FormatException"/>.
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
            else if (root.Source is not null && root.Source != ScopeSources.Units && root.Source != ScopeSources.Categories)
                problems.Add($"roots[{i}] has source '{root.Source}'; the sources are '{ScopeSources.Units}' and '{ScopeSources.Categories}'.");
            else if (root.Source is not null && root.CategoryParent is not null)
                problems.Add($"roots[{i}] has categoryParent on a source root, which does not use it.");
        }

        var areas = new HashSet<string>(StringComparer.Ordinal);
        if (manifest.NotCaptured is null)
            problems.Add("notCaptured is null.");
        for (var i = 0; i < (manifest.NotCaptured?.Count ?? 0); i++)
        {
            if (manifest.NotCaptured![i] is not { } entry)
            {
                problems.Add($"notCaptured[{i}] is null.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.Area)) problems.Add($"notCaptured[{i}] has no area.");
            else if (!areas.Add(entry.Area!)) problems.Add($"notCaptured[{i}] repeats area '{entry.Area}'.");
            if (string.IsNullOrWhiteSpace(entry.Reason)) problems.Add($"notCaptured[{i}] has no reason.");
        }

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
/// <c>BuiltInCategory</c> member name) or <see cref="Source"/> (a non-element root:
/// <c>units</c> or <c>categories</c>).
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

/// <summary>Names of the non-element root sources.</summary>
public static class ScopeSources
{
    public const string Units = "units";
    public const string Categories = "categories";
}
