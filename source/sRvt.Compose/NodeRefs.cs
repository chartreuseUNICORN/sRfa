using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using sRvt.Identity;
using sRvt.Serialization;

namespace sRvt.Compose;

/// <param name="Member">Dotted names of the members it is in; empty for a parameter or a face material.</param>
/// <param name="Raw">True for an element id the capture could not resolve: the target is its number, not a key.</param>
internal sealed record NodeRef(string Path, string Target, string Member, bool Raw = false);

/// <summary>The references in a node. Paths are written as <see cref="RemapTable"/> writes them.</summary>
internal static class NodeRefs
{
    private const string RawElementId = "Autodesk.Revit.DB.ElementId";
    private const string WorksetId = "Autodesk.Revit.DB.WorksetId";
    private const string WorksetParameter = "ELEM_PARTITION_PARAM";

    public static List<NodeRef> Of(Node node)
    {
        var refs = new List<NodeRef>();
        foreach (var member in Sorted(node.Members))
            Collect(member.Value, $"members['{member.Key}']", member.Key, refs);

        for (var i = 0; i < (node.Parameters?.Count ?? 0); i++)
            Collect(node.Parameters![i]?.Value, $"parameters[{Text(i)}].value", "", refs);

        foreach (var (path, material, _) in FaceMaterials(node.Geometry))
            refs.Add(new NodeRef(path, material, ""));
        return refs;
    }

    /// <summary>
    /// A copy of <paramref name="node"/> that is safe to write to the target: references are
    /// translated, and what has no meaning there is <c>denied</c> or, for <c>UniqueId</c>, left out.
    /// </summary>
    /// <remarks>
    /// A source key must not be left in it. Documents saved from one ancestor share UniqueIds, so
    /// the key could name some other object of the target.
    /// </remarks>
    /// <param name="usable">Whether a reference has a target.</param>
    /// <param name="unmet">Called with the path and target of each reference that has none.</param>
    public static Node Portable(Node node, RemapTable remap, Func<string, bool> usable, Action<string, string> unmet)
    {
        var strip = new Stripper(usable, unmet);
        var members = strip.Values(node.Members, "members") ?? new Dictionary<string, ValueNode>();
        members.Remove("UniqueId");

        return remap.Rewrite(new Node
        {
            Class = node.Class,
            Category = node.Category,
            Name = node.Name,
            Members = members,
            Parameters = (node.Parameters ?? new List<ParameterEntry>())
                .Select((p, i) => p is null ? null! : new ParameterEntry
                {
                    Kind = p.Kind,
                    Key = p.Key,
                    StorageType = p.StorageType,
                    Spec = p.Spec,
                    Value = p.Kind == ParameterKinds.BuiltIn && p.Key == WorksetParameter
                        ? ValueNode.Denied("workset")
                        : strip.Value(p.Value, $"parameters[{Text(i)}].value"),
                    Display = p.Display
                })
                .ToList(),
            Geometry = strip.Geometry(node.Geometry)
        }).Node;
    }

    private static void Collect(ValueNode? value, string path, string member, List<NodeRef> refs)
    {
        if (value is null) return;

        if (value.Kind == ValueKinds.Ref && !string.IsNullOrEmpty(value.Ref))
            refs.Add(new NodeRef(path, value.Ref!, member));

        if (IsRawId(value))
        {
            refs.Add(new NodeRef(path, RawId(value), member, Raw: true));
            return;
        }

        foreach (var pair in Sorted(value.Members))
            Collect(pair.Value, $"{path}.members['{pair.Key}']", member.Length == 0 ? "" : member + "." + pair.Key, refs);
        for (var i = 0; i < (value.Items?.Count ?? 0); i++)
            Collect(value.Items![i], $"{path}.items[{Text(i)}]", member, refs);
        foreach (var pair in Sorted(value.Entries))
            Collect(pair.Value, $"{path}.entries['{pair.Key}']", member, refs);
    }

    private static bool IsRawId(ValueNode value) => value.Kind == ValueKinds.Object && value.TypeName == RawElementId;

    private static string RawId(ValueNode value)
    {
        ValueNode? id = null;
        value.Members?.TryGetValue("Value", out id);
        return id?.AsInteger is { } number ? Text(number) : "";
    }

    private static IEnumerable<(string Path, string Material, Action Clear)> FaceMaterials(NodeGeometry? geometry)
    {
        for (var i = 0; i < (geometry?.Shapes?.Count ?? 0); i++)
        {
            var materials = geometry!.Shapes![i]?.FaceMaterials;
            for (var face = 0; face < (materials?.Count ?? 0); face++)
            {
                var index = face;
                if (!string.IsNullOrEmpty(materials![face]))
                    yield return ($"geometry.shapes[{Text(i)}].faceMaterials[{Text(face)}]", materials[face]!, () => materials[index] = null);
            }
        }
    }

    private static IEnumerable<KeyValuePair<string, ValueNode>> Sorted(Dictionary<string, ValueNode>? values) =>
        values is null ? Array.Empty<KeyValuePair<string, ValueNode>>() : values.OrderBy(v => v.Key, StringComparer.Ordinal);

    private static string Text(long number) => number.ToString(CultureInfo.InvariantCulture);

    private sealed class Stripper(Func<string, bool> usable, Action<string, string> unmet)
    {
        public Dictionary<string, ValueNode>? Values(Dictionary<string, ValueNode>? values, string path) =>
            values is null ? null : Sorted(values).ToDictionary(v => v.Key, v => Value(v.Value, $"{path}['{v.Key}']")!, StringComparer.Ordinal);

        public ValueNode? Value(ValueNode? value, string path)
        {
            if (value is null) return null;

            if (value.Kind == ValueKinds.Ref)
                return !string.IsNullOrEmpty(value.Ref) && usable(value.Ref!) ? value : Unmet(path, value.Ref ?? "");

            if (IsRawId(value))
                return Unmet(path, RawId(value));

            if (value.Kind == ValueKinds.Object && value.TypeName == WorksetId)
                return ValueNode.Denied("workset");

            if (value.Members is null && value.Items is null && value.Entries is null)
                return value;

            return new ValueNode
            {
                Kind = value.Kind,
                TypeName = value.TypeName,
                Ordered = value.Ordered,
                Members = Values(value.Members, path + ".members"),
                Items = value.Items?.Select((item, i) => Value(item, $"{path}.items[{Text(i)}]")!).ToList(),
                Entries = Values(value.Entries, path + ".entries")
            };
        }

        public NodeGeometry? Geometry(NodeGeometry? geometry)
        {
            if (geometry is null) return null;

            var copy = CanonicalJson.Deserialize<NodeGeometry>(CanonicalJson.Serialize(geometry));
            foreach (var (path, material, clear) in FaceMaterials(copy))
            {
                if (usable(material)) continue;
                unmet(path, material);
                clear();
            }

            return copy;
        }

        private ValueNode Unmet(string path, string target)
        {
            unmet(path, target);
            return ValueNode.Denied("no target");
        }
    }
}
