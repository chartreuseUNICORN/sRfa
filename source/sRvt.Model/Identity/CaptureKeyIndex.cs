// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt.Identity;

/// <summary>The objects a reference can be matched to: a capture here, a live document in an adapter.</summary>
public interface ITargetIndex
{
    /// <summary>The id of every object with <paramref name="key"/>, in any order; empty when there is none.</summary>
    IReadOnlyList<string> Find(LogicalKey key);

    /// <summary>
    /// The id of every object of this class and name whose logical key could not be worked out, in
    /// any order. Each may be the object a key asks for, so a match beside one is not certain. An
    /// index that can read every object it holds returns none.
    /// </summary>
    IReadOnlyList<string> FindUnidentified(string className, string name);

    /// <summary>
    /// The id of every object of this class and name that does have a logical key, in any order.
    /// Each may be what a source object without one stands for.
    /// </summary>
    IReadOnlyList<string> FindIdentified(string className, string name);

    /// <summary>Whether <paramref name="targetId"/> names an object in the target.</summary>
    bool Contains(string targetId);
}

/// <summary>
/// A node's key. <see cref="FallbackReason"/> says why the key is only the instance fallback, and
/// is null otherwise.
/// </summary>
public sealed record NodeKeyResult(LogicalKey Key, string? FallbackReason);

/// <summary>Several nodes sharing one key, in ordinal order.</summary>
public sealed record DuplicateKey(LogicalKey Key, IReadOnlyList<string> NodeKeys);

/// <summary>
/// The <see cref="LogicalKey"/> of every node in a capture, taken when the index is built.
/// </summary>
/// <remarks>
/// <para>In order:</para>
/// <list type="bullet">
/// <item>a built-in category is keyed by its built-in name;</item>
/// <item>a class with a row in <see cref="KeyRules"/> is keyed by that rule;</item>
/// <item>a view template (<c>IsTemplate</c> true) by name, <c>template</c> and <c>ViewType</c>;</item>
/// <item>anything else with a family name by a type key.</item>
/// </list>
/// <para>
/// Every other node gets the instance fallback. Being unlisted is a reason, not a gap to guess
/// over: a placed element's name is usually its type's, so it identifies nothing.
/// </para>
/// <para>
/// In a redacted capture a name that was removed is unknown, like one that was never captured, and so
/// is the title of the document. An object that is really called <c>redacted</c> in a capture that was
/// not redacted keeps its key.
/// </para>
/// </remarks>
public sealed class CaptureKeyIndex : ITargetIndex
{
    private readonly string? _document;
    private readonly bool _redacted;
    private readonly Dictionary<string, Node> _nodes;
    private readonly Dictionary<string, NodeKeyResult> _byNode = new(StringComparer.Ordinal);
    private readonly Dictionary<LogicalKey, List<string>> _byKey = new();
    private readonly Dictionary<(string Class, string Name), List<string>> _unidentified = new();
    private readonly Dictionary<(string Class, string Name), List<string>> _identified = new();
    private readonly Dictionary<string, int> _redactedOfClass = new(StringComparer.Ordinal);

    public CaptureKeyIndex(DocumentCapture capture)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));

        _redacted = CaptureRedactor.IsMarked(capture);
        _document = string.IsNullOrEmpty(capture.Source) || (_redacted && capture.Source!.Contains(CaptureRedactor.Redacted))
            ? null
            : capture.Source;

        // An empty node key is the validator's problem; it names nothing a ref could point at.
        _nodes = (capture.Nodes ?? new Dictionary<string, Node>())
            .Where(n => n.Key.Length > 0)
            .OrderBy(n => n.Key, StringComparer.Ordinal)
            .ToDictionary(n => n.Key, n => n.Value, StringComparer.Ordinal);
        var styleOwners = StyleOwners(_nodes);

        foreach (var pair in _nodes.OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            var owners = styleOwners.TryGetValue(pair.Key, out var found) ? found : new List<StyleOwner>();
            var result = Read(pair.Key, pair.Value, owners);
            _byNode[pair.Key] = result;
            Append(_byKey, result.Key, pair.Key);
            if (result.FallbackReason is NameRedacted or CategoryRedacted or FamilyRedacted)
                _redactedOfClass[pair.Value!.Class!] = RedactedOfClass(pair.Value.Class) + 1;

            if (result.FallbackReason != NotATemplate
                && !string.IsNullOrEmpty(pair.Value?.Class) && !string.IsNullOrEmpty(pair.Value!.Name))
            {
                Append(result.FallbackReason is null ? _identified : _unidentified, (pair.Value.Class!, pair.Value.Name!), pair.Key);
            }
        }

        Duplicates = _byKey
            .Where(k => k.Value.Count > 1)
            .OrderBy(k => k.Key.ToString(), StringComparer.Ordinal)
            .Select(k => new DuplicateKey(k.Key, k.Value))
            .ToList();
    }

    /// <summary>The one fallback that is a finding rather than missing data, so the view is nobody's rival.</summary>
    internal const string NotATemplate = "the view is not a template";

    private const string NameRedacted = "its name was redacted";
    private const string CategoryRedacted = "the name of the category it belongs to was redacted";
    private const string FamilyRedacted = "the name of its family was redacted";

    /// <summary>How many objects of the class have no logical key because a name was redacted.</summary>
    internal int RedactedOfClass(string? className) =>
        className is not null && _redactedOfClass.TryGetValue(className, out var count) ? count : 0;

    /// <summary>
    /// Whether <paramref name="nodeKey"/> holds the mark of a removed name. Another redaction can give the
    /// same key to another object, so nothing recorded under it before can be relied on.
    /// </summary>
    internal bool IsRenumbered(string nodeKey) => _redacted && CaptureRedactor.IsMarkedKey(nodeKey);

    /// <summary>Every key more than one node has, in ordinal order of the key's text.</summary>
    public IReadOnlyList<DuplicateKey> Duplicates { get; }

    /// <summary>
    /// The logical key of what <paramref name="nodeKey"/>, a node key or any <c>ref</c>, names. A
    /// built-in needs no node; a key that names nothing gets the fallback.
    /// </summary>
    public NodeKeyResult KeyOf(string nodeKey)
    {
        if (string.IsNullOrEmpty(nodeKey)) throw new ArgumentException("A node key is required.", nameof(nodeKey));

        if (_byNode.TryGetValue(nodeKey, out var known))
            return known;

        return BuiltInRefs.IsBuiltIn(nodeKey)
            ? new NodeKeyResult(LogicalKey.BuiltIn(nodeKey), null)
            : Fallback(nodeKey, null, "the capture has no such node");
    }

    public IReadOnlyList<string> Find(LogicalKey key) =>
        _byKey.TryGetValue(key, out var nodeKeys) ? nodeKeys : Array.Empty<string>();

    /// <summary>What <see cref="Find"/> gives, without <paramref name="nodeKey"/>.</summary>
    internal IReadOnlyList<string> FindOthers(LogicalKey key, string nodeKey)
    {
        if (!_byKey.TryGetValue(key, out var nodeKeys))
            return Array.Empty<string>();

        // Each list was filled in ordinal order.
        var index = nodeKeys.BinarySearch(nodeKey, StringComparer.Ordinal);
        return index < 0 ? nodeKeys : nodeKeys.Count == 1 ? Array.Empty<string>() : new AllBut(nodeKeys, index);
    }

    public IReadOnlyList<string> FindUnidentified(string className, string name) =>
        _unidentified.TryGetValue((className, name), out var nodeKeys) ? nodeKeys : Array.Empty<string>();

    public IReadOnlyList<string> FindIdentified(string className, string name) =>
        _identified.TryGetValue((className, name), out var nodeKeys) ? nodeKeys : Array.Empty<string>();

    public bool Contains(string targetId) => _byNode.ContainsKey(targetId);

    /// <summary>Null when the capture has no such node.</summary>
    internal Node? NodeAt(string nodeKey) => _nodes.TryGetValue(nodeKey, out var node) ? node : null;

    private NodeKeyResult Read(string nodeKey, Node? node, IReadOnlyList<StyleOwner> styleOwners)
    {
        if (BuiltInRefs.IsBuiltIn(nodeKey))
            return new NodeKeyResult(LogicalKey.BuiltIn(nodeKey), null);
        if (node is null)
            return Fallback(nodeKey, null, "the node is null");
        if (string.IsNullOrEmpty(node.Class))
            return Fallback(nodeKey, null, "the node has no class");

        var className = node.Class!;
        KeyRules.ByClass.TryGetValue(className, out var rule);
        var source = new KeySource(nodeKey, node, styleOwners);
        var builtIn = rule?.BuiltIn?.Read(source);
        var byName = rule?.ByName != false && string.IsNullOrEmpty(builtIn);
        if (byName && string.IsNullOrEmpty(node.Name))
            return Fallback(nodeKey, className, "the node has no name");

        var isTemplate = rule is null ? KeyRules.Find(node.Members, "IsTemplate")?.AsBool : null;
        if (isTemplate == false)
            return Fallback(nodeKey, className, NotATemplate);
        if (byName && _redacted && CaptureRedactor.IsMarkedName(node.Name))
            return Fallback(nodeKey, className, NameRedacted);

        if (rule is not null)
        {
            var qualifiers = new List<string>();
            foreach (var qualifier in rule.Qualifiers)
            {
                if (qualifier.Read(source) is not { } value)
                    return Fallback(nodeKey, className, qualifier.Missing);
                if (_redacted && CaptureRedactor.IsMarkedKey(value))
                    return Fallback(nodeKey, className, CategoryRedacted);
                qualifiers.Add(value);
            }

            if (rule.BuiltIn is not null && builtIn is null)
                return Fallback(nodeKey, className, rule.BuiltIn.Missing);
            if (!string.IsNullOrEmpty(builtIn))
                qualifiers.Add(builtIn!);
            return Keyed(LogicalKey.Named(className, node.Category, byName ? node.Name : null, qualifiers.ToArray()));
        }

        if (isTemplate == true)
        {
            return KeyRules.Text(KeyRules.Find(node.Members, "ViewType")) is { } viewType
                ? Keyed(LogicalKey.Named(className, node.Category, node.Name, "template", viewType))
                : Fallback(nodeKey, className, "the view template's ViewType is not captured");
        }

        if (KeyRules.Text(KeyRules.Find(node.Members, "FamilyName")) is { } familyName)
        {
            return string.IsNullOrEmpty(node.Category) && KeyRules.TypesNeedingCategory.Contains(className)
                ? Fallback(nodeKey, className, "the type's category is not captured, and families of different categories may share a name")
                : Keyed(LogicalKey.Type(className, node.Category, familyName, node.Name!));
        }

        if (_redacted && KeyRules.Find(node.Members, "FamilyName")?.Reason == CaptureRedactor.Redacted)
            return Fallback(nodeKey, className, FamilyRedacted);

        return Fallback(nodeKey, className, node.Stub == true
            ? $"a stub of class {className} carries no family name or other identifying member"
            : $"class {className} is not identified by name, and the node has no family name");
    }

    private static NodeKeyResult Keyed(LogicalKey key) => new(key, null);

    private NodeKeyResult Fallback(string nodeKey, string? className, string reason) =>
        new(LogicalKey.Instance(_document, className, nodeKey), reason);

    private static Dictionary<string, List<StyleOwner>> StyleOwners(Dictionary<string, Node> nodes)
    {
        var owners = new Dictionary<string, List<StyleOwner>>(StringComparer.Ordinal);
        foreach (var pair in nodes)
        {
            if (KeyRules.Find(pair.Value?.Members, KeyRules.StyleOwnerMember)?.Entries is not { } styles)
                continue;

            foreach (var style in styles)
            {
                if (style.Value?.Kind == ValueKinds.Ref && !string.IsNullOrEmpty(style.Value.Ref))
                    Append(owners, style.Value.Ref!, new StyleOwner(pair.Key, style.Key));
            }
        }

        return owners;
    }

    private static void Append<TKey, TItem>(Dictionary<TKey, List<TItem>> lists, TKey key, TItem item)
        where TKey : notnull
    {
        if (!lists.TryGetValue(key, out var list))
            lists[key] = list = new List<TItem>();
        list.Add(item);
    }
}
