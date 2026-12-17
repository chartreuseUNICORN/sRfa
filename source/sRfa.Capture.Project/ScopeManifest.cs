using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using sRfa.Serialization;

namespace sRfa.Capture.Project;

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
    /// Determinism overlay: entries in the <see cref="sRfa.Reflection.Walker.WalkerOptions.DeterminismDenyList"/>
    /// form (<c>Member</c>, <c>Type.Member</c> or <c>Full.Type.Member</c>).
    /// </summary>
    public List<string> DeterminismDenyList { get; set; } = new List<string>();

    /// <summary><c>DeclaringTypeName.Member</c> whose collection value is unordered.</summary>
    public List<string> UnorderedMembers { get; set; } = new List<string>();

    /// <summary>Collection type names (simple <c>Type.Name</c>) that are unordered wherever reached.</summary>
    public List<string> UnorderedCollectionTypes { get; set; } = new List<string>();

    public ScopeBudget Budget { get; set; } = new ScopeBudget();

    /// <summary>The checked-in manifest, embedded in this assembly.</summary>
    public static ScopeManifest LoadDefault()
    {
        var assembly = typeof(ScopeManifest).Assembly;
        using var stream = assembly.GetManifestResourceStream("sRfa.Capture.Project.ScopeManifest.json")
                           ?? throw new InvalidOperationException("ScopeManifest.json is not embedded.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return CanonicalJson.Deserialize<ScopeManifest>(reader.ReadToEnd());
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
