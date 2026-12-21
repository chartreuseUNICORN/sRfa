// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace sRvt;

/// <summary>
/// The type and enum names a capture uses: what <see cref="DocumentCapture.Types"/> describes. The
/// writer, the validator and the redactor all ask here, so they cannot disagree about it.
/// </summary>
public sealed class TypeUses
{
    public const string BuiltInCategory = "Autodesk.Revit.DB.BuiltInCategory";

    public const string BuiltInParameter = "Autodesk.Revit.DB.BuiltInParameter";

    /// <summary>The walker's label for one entry of a map whose keys have no text. It is not the name of a type.</summary>
    private const string PairLabel = "KeyValuePair";

    /// <summary>The <c>#n</c> the capture appends to the key of a repeated parameter.</summary>
    private static readonly Regex RepeatSuffix = new("#[0-9]+$", RegexOptions.CultureInvariant);

    private readonly HashSet<string> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _enums = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _values = new(StringComparer.Ordinal);

    private TypeUses()
    {
    }

    /// <summary>Classes of nodes, types of objects, and types of curves and surfaces. Not their bases.</summary>
    public IReadOnlyCollection<string> Types => _types;

    /// <summary>
    /// Per enum type, every name used: by enum values, and for the two built-in enums also by node
    /// categories, built-in refs and parameter keys.
    /// </summary>
    public IReadOnlyDictionary<string, HashSet<string>> EnumNames => _enums;

    /// <summary>The part of <see cref="EnumNames"/> that enum values use.</summary>
    public IReadOnlyDictionary<string, HashSet<string>> EnumValues => _values;

    public static TypeUses Of(DocumentCapture capture)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));

        var uses = new TypeUses();
        foreach (var node in capture.Nodes?.Values ?? Enumerable.Empty<Node>())
            uses.AddNode(node);
        foreach (var shape in capture.Geometry?.Values ?? Enumerable.Empty<GeometryBlob>())
            uses.AddShape(shape);
        return uses;
    }

    /// <summary>
    /// None yet, for a capture whose nodes and shapes come one at a time. What <see cref="Of"/> gives once
    /// every one is added, in any order: these are sets.
    /// </summary>
    public static TypeUses Empty() => new();

    /// <summary>What a node uses, its geometry included. Adding one twice changes nothing.</summary>
    public void AddNode(Node? node)
    {
        if (node is not null) Add(node);
    }

    /// <summary>What the geometry of a node uses, for geometry that is set after the node was added.</summary>
    public void AddGeometry(NodeGeometry? geometry)
    {
        foreach (var placed in geometry?.Shapes ?? new List<PlacedShape>())
        {
            foreach (var material in placed?.FaceMaterials ?? new List<string?>())
                AddRef(material);
        }
    }

    /// <summary>What a shape uses: the types of its curves and surfaces, and their members.</summary>
    public void AddShape(GeometryBlob? shape)
    {
        foreach (var primitive in Primitives(shape))
        {
            AddType(primitive.Type);
            AddAll(primitive.Members?.Values);
        }
    }

    /// <summary>The part of a type table that these uses need: what is used, and the bases of that.</summary>
    internal Dictionary<string, TypeDef> Needed(Dictionary<string, TypeDef> types)
    {
        var needed = new Dictionary<string, TypeDef>(StringComparer.Ordinal);
        foreach (var used in _types.Concat(_enums.Keys))
        {
            for (var name = used;
                 name is not null && !needed.ContainsKey(name) && types.TryGetValue(name, out var type) && type is not null;
                 name = type.Base)
            {
                needed.Add(name, new TypeDef
                {
                    Base = type.Base,
                    Values = type.Values?
                        .Where(v => _enums.TryGetValue(name, out var names) && names.Contains(v.Key))
                        .ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal)
                });
            }
        }
        return needed;
    }

    internal static string WithoutRepeatSuffix(string parameterKey) => RepeatSuffix.Replace(parameterKey, "");

    /// <summary>The curves, the surfaces and the free geometry of a shape.</summary>
    internal static IEnumerable<PrimitiveDef> Primitives(GeometryBlob? shape)
    {
        if (shape is null) return Enumerable.Empty<PrimitiveDef>();

        var solids = (shape.Solids ?? new List<BRepDef>()).Where(s => s is not null).ToList();
        return solids.SelectMany(s => s.Edges ?? new List<EdgeDef>()).Select(e => e?.Curve)
            .Concat(solids.SelectMany(s => s.Faces ?? new List<FaceDef>()).Select(f => f?.Surface))
            .Concat(shape.Primitives ?? new List<PrimitiveDef>())
            .Where(p => p is not null)
            .Select(p => p!);
    }

    private void Add(Node node)
    {
        AddType(node.Class);
        AddName(_enums, BuiltInCategory, node.Category);
        AddAll(node.Members?.Values);

        foreach (var parameter in node.Parameters ?? new List<ParameterEntry>())
        {
            if (parameter is null) continue;
            if (parameter.Kind == ParameterKinds.BuiltIn && parameter.Key is not null)
                AddName(_enums, BuiltInParameter, WithoutRepeatSuffix(parameter.Key));
            Add(parameter.Value);
        }

        AddGeometry(node.Geometry);
    }

    private void AddAll(IEnumerable<ValueNode>? values)
    {
        if (values is null) return;
        foreach (var value in values) Add(value);
    }

    private void Add(ValueNode? value)
    {
        if (value is null) return;

        switch (value.Kind)
        {
            case ValueKinds.Object when value.TypeName != PairLabel:
                AddType(value.TypeName);
                break;
            case ValueKinds.Enum:
                AddName(_enums, value.TypeName, value.AsString);
                AddName(_values, value.TypeName, value.AsString);
                break;
            case ValueKinds.Ref:
                AddRef(value.Ref);
                break;
        }

        AddAll(value.Members?.Values);
        AddAll(value.Items);
        AddAll(value.Entries?.Values);
    }

    /// <summary>A built-in line pattern has no enum, so it has no number.</summary>
    private void AddRef(string? target)
    {
        if (target is null) return;
        if (target.StartsWith(BuiltInRefs.CategoryPrefix, StringComparison.Ordinal))
            AddName(_enums, BuiltInCategory, target.Substring(BuiltInRefs.CategoryPrefix.Length));
        else if (target.StartsWith(BuiltInRefs.ParameterPrefix, StringComparison.Ordinal))
            AddName(_enums, BuiltInParameter, target.Substring(BuiltInRefs.ParameterPrefix.Length));
    }

    private void AddType(string? name)
    {
        if (!string.IsNullOrEmpty(name)) _types.Add(name!);
    }

    private static void AddName(Dictionary<string, HashSet<string>> enums, string? type, string? name)
    {
        if (string.IsNullOrEmpty(type) || string.IsNullOrEmpty(name)) return;
        if (!enums.TryGetValue(type!, out var names))
            enums[type!] = names = new HashSet<string>(StringComparer.Ordinal);
        names.Add(name!);
    }
}
