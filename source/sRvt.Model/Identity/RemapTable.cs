// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Identity;

/// <summary>A reference or workset id <see cref="RemapTable.Rewrite(Node)"/> could not translate.</summary>
/// <param name="Path">Where it is in the source node, e.g. <c>members['Layers'].items[2]</c>.</param>
/// <param name="Target">The source key, or the number of a raw element id or workset id.</param>
/// <param name="Reason">Why it was not translated.</param>
public sealed record UnresolvedRef(string Path, string Target, string Reason);

/// <summary>
/// A rewritten copy of a node. It still holds every source id that the two lists report.
/// </summary>
/// <remarks>
/// The paths in both lists point into the <b>source</b> node. Do not follow one into the copy:
/// unordered lists are sorted again there, so the same index can hold another item.
/// </remarks>
/// <param name="Node">The copy.</param>
/// <param name="Unresolved">Element references. The copy is safe to compose only when this is empty.</param>
/// <param name="Worksets">
/// Workset ids. They do not block composing, and in a workshared source nearly every element has
/// one, but these ids must not be written to the target.
/// </param>
public sealed record RewrittenNode(
    Node Node,
    IReadOnlyList<UnresolvedRef> Unresolved,
    IReadOnlyList<UnresolvedRef> Worksets);

/// <summary>
/// Which target object each source node became. One table covers one source document: node keys of
/// documents saved from a common ancestor overlap.
/// </summary>
/// <remarks>Several sources may share a target; one source never has two.</remarks>
public sealed class RemapTable
{
    /// <summary>The built-in parameter holding an element's workset, as a plain integer.</summary>
    private const string WorksetParameter = "ELEM_PARTITION_PARAM";

    private const string RawElementIdType = "Autodesk.Revit.DB.ElementId";
    private const string WorksetIdType = "Autodesk.Revit.DB.WorksetId";

    /// <summary>What one rewrite could not translate.</summary>
    private sealed class Report
    {
        public List<UnresolvedRef> Unresolved { get; } = new();
        public List<UnresolvedRef> Worksets { get; } = new();
    }

    private readonly Dictionary<string, string> _entries = new(StringComparer.Ordinal);

    /// <summary>Source node key to target id.</summary>
    public IReadOnlyDictionary<string, string> Entries => _entries;

    /// <summary>Record an entry. Repeating one is harmless.</summary>
    /// <exception cref="InvalidOperationException">The source already has a different target; the first is kept.</exception>
    public void Add(string sourceKey, string targetId)
    {
        if (string.IsNullOrEmpty(sourceKey)) throw new ArgumentException("A source key is required.", nameof(sourceKey));
        if (string.IsNullOrEmpty(targetId)) throw new ArgumentException("A target id is required.", nameof(targetId));

        if (!_entries.TryGetValue(sourceKey, out var existing))
            _entries[sourceKey] = targetId;
        else if (!string.Equals(existing, targetId, StringComparison.Ordinal))
            throw new InvalidOperationException($"'{sourceKey}' is already mapped to '{existing}', so it cannot also map to '{targetId}'.");
    }

    public bool TryGet(string sourceKey, [NotNullWhen(true)] out string? targetId) =>
        _entries.TryGetValue(sourceKey, out targetId);

    /// <summary>
    /// A copy of <paramref name="node"/> with every <c>ref</c>, at any depth of its members and
    /// parameters and on the faces of its shapes, pointing at its target. The source is not
    /// changed, and the copy shares nothing with it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A built-in ref stays as it is unless the table has an entry for it. A <c>geometry</c> hash is
    /// not an element reference and is never touched. A raw <c>ElementId</c> object (an id the
    /// capture could not resolve) means nothing in another document, so it is reported.
    /// </para>
    /// <para>
    /// <b>Workset ids are reported apart</b>, in <see cref="RewrittenNode.Worksets"/>, both the
    /// <c>WorksetId</c> member and the <c>ELEM_PARTITION_PARAM</c> parameter: the capture has no
    /// workset names to translate them by. Zero and -1 are not reported. -1 is Revit's invalid
    /// id, and zero is what every element of a document without worksharing has (all 295 in the
    /// Snowdon capture).
    /// </para>
    /// <para>
    /// <b>Unordered lists are sorted again.</b> The capture sorts them by canonical text, which
    /// includes the refs, so new targets would leave them out of order. Two refs that now share a
    /// target both stay.
    /// </para>
    /// <para>
    /// <b>Shapes are ordered again</b> by <see cref="GeometryHasher.Order"/>, which ends with their
    /// face materials. The shape and placement hashes are not references and stay.
    /// </para>
    /// <para>
    /// <b>Geometry blobs are not rewritten</b>, so one can be copied to another document under the
    /// same hash. The capture never puts a reference in one: it drops every id from a
    /// <see cref="PrimitiveDef"/>, and materials are on the <see cref="PlacedShape"/>. The format
    /// does not forbid a <c>ref</c> there, and one from another writer would go unreported.
    /// </para>
    /// <para>
    /// <b>Map keys are copied as text.</b> An element id cannot be one: the walker writes a
    /// dictionary with non-scalar keys as a list of <c>KeyValuePair</c> objects, whose <c>Key</c>
    /// is an ordinary ref. A capture descriptor that keyed a map by UniqueId would break this.
    /// </para>
    /// <para>
    /// <b>Repeat suffixes are kept as they are.</b> When two map keys or two parameters share a
    /// name, the capture numbers them <c>key#2</c>, <c>key#3</c> in an order that ends with the
    /// canonical text of the value, refs included. After a rewrite that order may differ from a
    /// fresh capture of the target. It cannot be redone here: the key types it also sorts by are
    /// not in the file, and a real key may itself end in <c>#2</c>. So compare such entries by
    /// value, not by suffix.
    /// </para>
    /// <para>
    /// <b>Plain strings are copied too</b>, including an element's <c>UniqueId</c> member, which
    /// keeps the source's value. It is read-only in Revit, so it must not be composed.
    /// </para>
    /// </remarks>
    public RewrittenNode Rewrite(Node node)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));

        var report = new Report();
        var copy = new Node
        {
            Class = node.Class,
            Category = node.Category,
            Name = node.Name,
            Stub = node.Stub,
            ElementId = node.ElementId,
            Members = Rewrite(node.Members, "members", report)!,
            Parameters = node.Parameters?.Select((p, i) => Rewrite(p, $"parameters[{Text(i)}].value", report)).ToList()!,
            Geometry = Rewrite(node.Geometry, report)
        };

        return new RewrittenNode(copy, report.Unresolved, report.Worksets);
    }

    private ParameterEntry Rewrite(ParameterEntry? parameter, string path, Report report)
    {
        if (parameter is null) return null!;

        if (parameter.Kind == ParameterKinds.BuiltIn && parameter.Key == WorksetParameter && parameter.Value?.AsInteger is { } workset)
            ReportWorkset(workset, path, report);

        return new ParameterEntry
        {
            Kind = parameter.Kind,
            Key = parameter.Key,
            StorageType = parameter.StorageType,
            Spec = parameter.Spec,
            Value = Rewrite(parameter.Value, path, report),
            Display = parameter.Display
        };
    }

    /// <summary>Copied through its own JSON, so a property added to any geometry type is carried without a change here.</summary>
    private NodeGeometry? Rewrite(NodeGeometry? geometry, Report report)
    {
        if (geometry is null) return null;

        var copy = CanonicalJson.Deserialize<NodeGeometry>(CanonicalJson.Serialize(geometry));
        if (geometry.Shapes is null)
        {
            copy.Shapes = null!;
            return copy;
        }

        for (var i = 0; i < copy.Shapes.Count; i++)
        {
            if (copy.Shapes[i]?.FaceMaterials is not { } materials) continue;

            for (var face = 0; face < materials.Count; face++)
            {
                if (materials[face] is { } material)
                    materials[face] = Translate(material, $"geometry.shapes[{Text(i)}].faceMaterials[{Text(face)}]", report);
            }
        }

        if (copy.Shapes.All(s => s is not null))
            copy.Shapes = GeometryHasher.Order(copy.Shapes);
        return copy;
    }

    /// <param name="id">Null when the capture could not read the number.</param>
    private static void ReportWorkset(long? id, string path, Report report)
    {
        // Zero and -1 (InvalidWorksetId) name no workset.
        if (id is not (0 or -1))
            report.Worksets.Add(new UnresolvedRef(path, Text(id), "a workset id, which means nothing in another document"));
    }

    /// <summary>In ordinal key order, so that the report does not depend on how the dictionary was filled.</summary>
    private Dictionary<string, ValueNode>? Rewrite(Dictionary<string, ValueNode>? values, string path, Report report)
    {
        if (values is null) return null;

        var copy = new Dictionary<string, ValueNode>(StringComparer.Ordinal);
        foreach (var pair in values.OrderBy(v => v.Key, StringComparer.Ordinal))
            copy[pair.Key] = Rewrite(pair.Value, $"{path}['{pair.Key}']", report)!;
        return copy;
    }

    private ValueNode? Rewrite(ValueNode? value, string path, Report report)
    {
        if (value is null) return null;

        var items = value.Items?.Select((item, i) => Rewrite(item, $"{path}.items[{Text(i)}]", report)!).ToList();
        if (items is not null && value.Ordered == false)
            items = items.OrderBy(SortText, StringComparer.Ordinal).ToList();

        if (value.Kind == ValueKinds.Object && value.TypeName == RawElementIdType)
        {
            report.Unresolved.Add(new UnresolvedRef(path, Text(KeyRules.Find(value.Members, "Value")?.AsInteger),
                "a raw element id, which the capture could not resolve"));
        }
        else if (value.Kind == ValueKinds.Object && value.TypeName == WorksetIdType)
        {
            ReportWorkset(KeyRules.Find(value.Members, "IntegerValue")?.AsInteger, path, report);
        }

        return new ValueNode
        {
            Kind = value.Kind,
            AsDouble = value.AsDouble,
            AsInteger = value.AsInteger,
            AsBool = value.AsBool,
            AsString = value.AsString,
            Ref = value.Kind == ValueKinds.Ref ? Translate(value.Ref, path, report) : value.Ref,
            TypeName = value.TypeName,
            Members = Rewrite(value.Members, path + ".members", report),
            Items = items,
            Ordered = value.Ordered,
            Entries = Rewrite(value.Entries, path + ".entries", report),
            Reason = value.Reason,
            Count = value.Count
        };
    }

    private string? Translate(string? source, string path, Report report)
    {
        if (string.IsNullOrEmpty(source))
        {
            report.Unresolved.Add(new UnresolvedRef(path, "", "the ref has no target"));
            return source;
        }

        if (_entries.TryGetValue(source!, out var target)) return target;
        if (!BuiltInRefs.IsBuiltIn(source))
            report.Unresolved.Add(new UnresolvedRef(path, source!, "the remap table has no entry for it"));
        return source;
    }

    /// <summary>What the capture's walker sorts an unordered list by.</summary>
    private static string SortText(ValueNode? item) => item is null ? "" : CanonicalJson.Serialize(item);

    private static string Text(long? number) => number?.ToString(CultureInfo.InvariantCulture) ?? "";
}
