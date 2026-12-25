using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace sRvt.Compose;

/// <summary>An object of a capture that Compose can create.</summary>
/// <param name="Key">For <see cref="ComposeRequest"/>.</param>
/// <param name="ElementId">The number Revit shows, taken from the end of the <c>UniqueId</c>. In a workshared model it can be an earlier one. Null for a line style, which is a category and no element.</param>
public sealed record ComposeCandidate(string Key, string Class, string? Name, long? ElementId, SupportRow Support)
{
    /// <summary>The name and the element id, for a list.</summary>
    public string Label => (string.IsNullOrEmpty(Name) ? "(no name)" : Name)
        + (ElementId is { } id ? " [" + id.ToString(CultureInfo.InvariantCulture) + "]" : "");
}

/// <summary>The candidates of one class that a search leaves, by name.</summary>
/// <param name="Class">As in <see cref="Node.Class"/>.</param>
/// <param name="Title">The class without its namespace, with the kinds of object where the class does not say them.</param>
/// <param name="Total">How many there are without the search.</param>
public sealed record CandidateClass(string Class, string Title, int Total, IReadOnlyList<ComposeCandidate> Items);

/// <summary>An object of the capture that a candidate refers to.</summary>
/// <param name="CanCreate">Whether Compose can create it too. Otherwise the target must have it.</param>
public sealed record CandidateUse(string Key, string? Class, string? Name, bool CanCreate);

/// <summary>What a capture holds that Compose can create, to choose from.</summary>
/// <remarks>
/// Left out are a stub, which has no values; what can only be updated; a kind without a way to make it
/// (<see cref="SupportRow.NoRoute"/>); and a graphics style, which comes with its line style.
/// </remarks>
public sealed class ComposeCatalog
{
    private readonly DocumentCapture _source;
    private readonly Dictionary<string, ComposeCandidate> _byKey = new(StringComparer.Ordinal);
    private readonly List<(string Class, string Title, List<ComposeCandidate> Items)> _classes;
    private readonly List<(string? Name, long? ElementId)> _others = new();

    public ComposeCatalog(DocumentCapture source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));

        foreach (var pair in source.Nodes ?? new Dictionary<string, Node>())
        {
            if (pair.Value is not { } node) continue;

            var id = UniqueIds.ElementId(pair.Key);
            var support = ComposeSupport.Of(node);
            if (CanCreate(node, support))
                _byKey.Add(pair.Key, new ComposeCandidate(pair.Key, node.Class!, node.Name, id, support));
            else if (node.Class != CompanionObjects.Class)
                _others.Add((node.Name, id));
        }

        _classes = _byKey.Values.GroupBy(c => c.Class, StringComparer.Ordinal)
            .Select(g => (Class: g.Key, Title: Title(g.Key, g.Select(c => c.Support.Kind)), Items: g
                .OrderBy(c => string.IsNullOrEmpty(c.Name))
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Key, StringComparer.Ordinal).ToList()))
            .OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public DocumentCapture Source => _source;

    /// <summary>How many objects can be created.</summary>
    public int Count => _byKey.Count;

    /// <summary>Null when the capture has no such object, or it cannot be created.</summary>
    public ComposeCandidate? Candidate(string key) => _byKey.TryGetValue(key, out var candidate) ? candidate : null;

    /// <summary>The candidates that match, by class. A class without a match is left out.</summary>
    /// <param name="search">
    /// Words that must all match. A word matches when the name has it, whatever the case of its letters, or when the
    /// element id starts with it. Without any, everything does.
    /// </param>
    public IReadOnlyList<CandidateClass> Find(string search)
    {
        var words = Words(search);
        return _classes
            .Select(c => new CandidateClass(c.Class, c.Title, c.Items.Count, c.Items.Where(i => Matches(i.Name, i.ElementId, words)).ToList()))
            .Where(c => c.Items.Count > 0).ToList();
    }

    /// <summary>How many objects match that Compose cannot create, so that a search for one is not a riddle.</summary>
    public int CountOthers(string search)
    {
        var words = Words(search);
        return _others.Count(o => Matches(o.Name, o.ElementId, words));
    }

    /// <summary>The objects of the capture that a candidate refers to, once each, by class and name. Built-in ones are left out.</summary>
    public IReadOnlyList<CandidateUse> Uses(string key)
    {
        if (Candidate(key) is not { } candidate) return Array.Empty<CandidateUse>();

        return NodeRefs.Of(candidate.Support.Comparable(_source.Nodes[key]))
            .Where(r => !r.Raw && r.Target != key).Select(r => r.Target).Distinct(StringComparer.Ordinal)
            .Where(t => _source.Nodes.TryGetValue(t, out var node) && node is not null && !BuiltInRefs.IsBuiltIn(t) && node.Class != CompanionObjects.Class)
            .Select(t => new CandidateUse(t, _source.Nodes[t].Class, _source.Nodes[t].Name, _byKey.ContainsKey(t)))
            .OrderBy(u => u.Class, StringComparer.Ordinal).ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.Key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The class without the namespace that nearly every one has.</summary>
    public static string ShortClass(string? name)
    {
        const string Namespace = "Autodesk.Revit.DB.";
        if (string.IsNullOrEmpty(name)) return "(no class)";
        return name!.StartsWith(Namespace, StringComparison.Ordinal) ? name.Substring(Namespace.Length) : name;
    }

    private static bool CanCreate(Node node, SupportRow support) =>
        node.Stub != true && node.Class is not null && node.Class != CompanionObjects.Class
        && support is { Level: not SupportLevel.Unsupported, OnlySetInPlace: false, NoRoute: null };

    private static string Title(string className, IEnumerable<string> kinds)
    {
        var name = ShortClass(className);
        var told = kinds.Distinct(StringComparer.Ordinal).Where(k => !string.Equals(k.Replace(" ", ""), name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        return told.Count == 0 ? name : $"{name}: {string.Join(", ", told)}";
    }

    private static string[] Words(string search) => (search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool Matches(string? name, long? id, string[] words)
    {
        var number = id?.ToString(CultureInfo.InvariantCulture);
        return words.All(w => name?.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0 || number?.StartsWith(w, StringComparison.Ordinal) == true);
    }
}
