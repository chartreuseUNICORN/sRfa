// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace sRvt.Serialization;

/// <summary>
/// The shapes of project-capture schema version 2 (docs/SCHEMA-V2-DESIGN.md, "Declarations"): the grammar, and the
/// join that derives a place's declaration from the values found there.
/// </summary>
/// <remarks>
/// A shape is kept as its text. Two values outside the grammar take part in the join: <see cref="NoItem"/>, the
/// item of a container with no evidence yet, and <see cref="Any"/> as a whole shape, which means mixed. Null
/// means no evidence.
/// </remarks>
internal static class Shapes
{
    public const string Double = "double";
    public const string Int = "int";
    public const string Bool = "bool";
    public const string String = "string";
    public const string TypeId = "typeId";
    public const string Ref = "ref";
    public const string Geometry = "geometry";
    public const string Any = "any";

    /// <summary>The item of a container that has given no evidence about its items yet.</summary>
    public const string NoItem = "~";

    public const string EnumHead = "enum ";
    public const string ObjectHead = "object ";
    public const string ListHead = "list ";
    public const string SetHead = "set ";
    public const string MapHead = "map ";

    /// <summary>The head of a list, set or map shape, or null for any other.</summary>
    public static string? ContainerHead(string shape) =>
        shape.StartsWith(ListHead, StringComparison.Ordinal) ? ListHead
        : shape.StartsWith(SetHead, StringComparison.Ordinal) ? SetHead
        : shape.StartsWith(MapHead, StringComparison.Ordinal) ? MapHead
        : null;

    public static bool IsTerminal(string shape) => shape is Double or Int or Bool or String or TypeId or Ref or Geometry;

    /// <summary>Whether <paramref name="shape"/> is in the grammar; <c>any</c> only as an item.</summary>
    /// <remarks>One pass over the text, which is not copied: the time is linear in its length.</remarks>
    public static bool IsValid(string? shape, bool item = false)
    {
        if (shape is null) return false;
        var at = 0;
        while (true)
        {
            if (IsAt(shape, at, Any)) return item;
            if (IsAt(shape, at, Double) || IsAt(shape, at, Int) || IsAt(shape, at, Bool) || IsAt(shape, at, String)
                || IsAt(shape, at, TypeId) || IsAt(shape, at, Ref) || IsAt(shape, at, Geometry))
            {
                return true;
            }

            if (StartsAt(shape, at, EnumHead)) return shape.Length - at > EnumHead.Length;
            if (StartsAt(shape, at, ObjectHead)) return shape.Length - at > ObjectHead.Length;
            var head = StartsAt(shape, at, ListHead) ? ListHead : StartsAt(shape, at, SetHead) ? SetHead : StartsAt(shape, at, MapHead) ? MapHead : null;
            if (head is null) return false;
            at += head.Length;
            item = true;
        }
    }

    private static bool IsAt(string shape, int at, string word) =>
        shape.Length - at == word.Length && string.CompareOrdinal(shape, at, word, 0, word.Length) == 0;

    private static bool StartsAt(string shape, int at, string head) =>
        shape.Length - at >= head.Length && string.CompareOrdinal(shape, at, head, 0, head.Length) == 0;

    /// <summary>The join of the evidence at one place: null is no evidence, <see cref="Any"/> is mixed.</summary>
    public static string? Join(string? a, string? b)
    {
        if (a is null || (a == NoItem && b is not null)) return b;
        if (b is null || b == NoItem || a == b) return a;
        if (a == Any || b == Any) return Any;
        if (ContainerHead(a) is { } head && b.StartsWith(head, StringComparison.Ordinal))
            return head + Join(a.Substring(head.Length), b.Substring(head.Length));
        return Any;
    }

    /// <summary>Whether a value of shape <paramref name="have"/> can be bare where <paramref name="declared"/> is: a container by its head.</summary>
    public static bool Fits(string have, string declared) =>
        ContainerHead(declared) is { } head ? have.StartsWith(head, StringComparison.Ordinal) : have == declared;

    /// <summary>A joined shape as it is declared: an item with no evidence becomes <c>any</c>.</summary>
    public static string Finish(string shape) =>
        ContainerHead(shape) is { } head ? head + Finish(shape.Substring(head.Length)) : shape == NoItem ? Any : shape;

    /// <summary>The item shape of a declared container, or null when it is <c>any</c>.</summary>
    public static string? Item(string container, string head)
    {
        var item = container.Substring(head.Length);
        return item == Any ? null : item;
    }

    /// <summary>
    /// The shape <paramref name="value"/> has if it may be written bare, ignoring its children's own form, or null
    /// when it is always tagged (null, error, denied, truncated, legacy, non-finite, unknown, anything not exact).
    /// A container's item is the join of its items' shapes, <see cref="NoItem"/> when they give none.
    /// </summary>
    public static string? Of(JsonElement value) => Of(value, ValueFields.Of(value));

    public static string? Of(JsonElement value, ValueFields fields)
    {
        if (fields.Kind is not { } kind || fields.Odd) return null;
        switch (kind)
        {
            // Only what reads back as it was: a bare number that the decoder would refuse stays tagged.
            case Double when fields.Count == 2 && fields.AsDouble.ValueKind == JsonValueKind.Number
                                                && fields.AsDouble.TryGetDouble(out var number) && !double.IsNaN(number) && !double.IsInfinity(number):
                return Double;
            case Int when fields.Count == 2 && fields.AsInteger.ValueKind == JsonValueKind.Number && fields.AsInteger.TryGetInt64(out _):
                return Int;
            case Bool when fields.Count == 2 && fields.AsBool.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return Bool;
            case String or TypeId when fields.Count == 2 && fields.AsString.ValueKind == JsonValueKind.String:
                return kind;
            case Ref or Geometry when fields.Count == 2 && fields.Ref.ValueKind == JsonValueKind.String:
                return kind;
            case "enum" when fields.Count == 3 && Json.Text(fields.TypeName) is { } enumType && Json.Text(fields.AsString) is not null:
                return EnumHead + enumType;
            case "object" when fields.Count == 3 && Json.Text(fields.TypeName) is { } objectType
                                                   && fields.Members.ValueKind == JsonValueKind.Object:
                return ObjectHead + objectType;
            case "list" when fields.Count == 3 && fields.Items.ValueKind == JsonValueKind.Array
                                               && fields.Ordered.ValueKind is JsonValueKind.True or JsonValueKind.False:
            {
                string? item = null;
                foreach (var child in fields.Items.EnumerateArray()) item = Join(item, Of(child));
                return (fields.Ordered.ValueKind == JsonValueKind.True ? ListHead : SetHead) + (item ?? NoItem);
            }
            case "map" when fields.Count == 2 && fields.Entries.ValueKind == JsonValueKind.Object:
            {
                string? item = null;
                foreach (var child in fields.Entries.EnumerateObject()) item = Join(item, Of(child.Value));
                return MapHead + (item ?? NoItem);
            }
            default:
                return null;
        }
    }
}

/// <summary>The fields of a version 1 value object, read once: which are there, how many, and whether any is unknown or repeated.</summary>
internal struct ValueFields
{
    public string? Kind;
    public int Count;
    public bool Odd;
    public JsonElement AsDouble, AsInteger, AsBool, AsString, Ref, TypeName, Members, Items, Ordered, Entries;

    public static ValueFields Of(JsonElement value)
    {
        var fields = new ValueFields();
        if (value.ValueKind != JsonValueKind.Object) return fields;

        var kindSeen = false;
        foreach (var property in value.EnumerateObject())
        {
            fields.Count++;
            switch (property.Name)
            {
                case "kind":
                    if (kindSeen) fields.Odd = true;
                    kindSeen = true;
                    fields.Kind = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                    if (fields.Kind is null) fields.Odd = true;
                    break;
                case "asDouble": Set(ref fields.AsDouble, property.Value, ref fields.Odd); break;
                case "asInteger": Set(ref fields.AsInteger, property.Value, ref fields.Odd); break;
                case "asBool": Set(ref fields.AsBool, property.Value, ref fields.Odd); break;
                case "asString": Set(ref fields.AsString, property.Value, ref fields.Odd); break;
                case "ref": Set(ref fields.Ref, property.Value, ref fields.Odd); break;
                case "typeName": Set(ref fields.TypeName, property.Value, ref fields.Odd); break;
                case "members": Set(ref fields.Members, property.Value, ref fields.Odd); break;
                case "items": Set(ref fields.Items, property.Value, ref fields.Odd); break;
                case "ordered": Set(ref fields.Ordered, property.Value, ref fields.Odd); break;
                case "entries": Set(ref fields.Entries, property.Value, ref fields.Odd); break;
                default: fields.Odd = true; break;
            }
        }

        return fields;
    }

    private static void Set(ref JsonElement field, JsonElement value, ref bool odd)
    {
        if (field.ValueKind != JsonValueKind.Undefined) odd = true;
        field = value;
    }
}

/// <summary>Small helpers over <see cref="JsonElement"/>.</summary>
internal static class Json
{
    /// <summary>Non-empty text, or null.</summary>
    public static string? Text(JsonElement element) =>
        element.ValueKind == JsonValueKind.String && element.GetString() is { Length: > 0 } text ? text : null;

    /// <summary>The last property of that name, as a deserializer binds it; default when there is none.</summary>
    public static JsonElement Get(JsonElement element, string name)
    {
        var found = default(JsonElement);
        if (element.ValueKind != JsonValueKind.Object) return found;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name == name) found = property.Value;
        }

        return found;
    }

    public static bool Has(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name == name) return true;
        }

        return false;
    }

    /// <summary>The properties in ordinal key order; a repeated key throws as <see cref="CanonicalJsonStreamWriter.WriteSorted(Utf8JsonWriter, JsonElement)"/> does.</summary>
    public static List<JsonProperty> Sorted(JsonElement element)
    {
        var properties = new List<JsonProperty>();
        foreach (var property in element.EnumerateObject()) properties.Add(property);
        properties.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        for (var i = 1; i < properties.Count; i++)
        {
            if (properties[i].Name == properties[i - 1].Name)
                throw new ArgumentException($"An item with the same key has already been added. Key: {properties[i].Name}");
        }

        return properties;
    }

    /// <summary>The raw text of <paramref name="element"/> for a message: its first 80 characters, and an ellipsis for the rest.</summary>
    public static string Excerpt(JsonElement element)
    {
        var text = element.GetRawText();
        return text.Length <= 80 ? text : text.Substring(0, 80) + "...";
    }

    public static string KindName(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "an array",
        JsonValueKind.String => "a string",
        JsonValueKind.Number => "a number",
        JsonValueKind.True or JsonValueKind.False => "a boolean",
        JsonValueKind.Null => "null",
        _ => "missing"
    };
}

/// <summary>One parameter definition of <c>declarations.parameters</c>.</summary>
internal sealed class ParameterDefinition
{
    public ParameterDefinition(string kind, string key, string? storageType, string? spec, string? value)
    {
        Kind = kind;
        Key = key;
        StorageType = storageType;
        Spec = spec;
        Value = value;
    }

    public string Kind { get; }
    public string Key { get; }
    public string? StorageType { get; }
    public string? Spec { get; }

    /// <summary>The shape of the value, or null for none.</summary>
    public string? Value { get; }

    /// <summary>The key for kinds <c>builtIn</c> and <c>shared</c>, <c>kind:key</c> for any other.</summary>
    public static string IdOf(string kind, string key) =>
        kind is ParameterKinds.BuiltIn or ParameterKinds.Shared ? key : kind + ":" + key;
}

/// <summary>
/// The <c>declarations</c> of a version 2 capture: the shape of each member of each type, and the parameter
/// definitions. Empty for a file without them.
/// </summary>
internal sealed class Declarations
{
    public static readonly Declarations Empty = new(
        new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal),
        new Dictionary<string, ParameterDefinition>(StringComparer.Ordinal));

    public Declarations(Dictionary<string, Dictionary<string, string>> types, Dictionary<string, ParameterDefinition> parameters)
    {
        Types = types;
        Parameters = parameters;
    }

    public Dictionary<string, Dictionary<string, string>> Types { get; }

    public Dictionary<string, ParameterDefinition> Parameters { get; }

    /// <summary>The declared shape of member <paramref name="member"/> of <paramref name="type"/>, or null.</summary>
    public string? MemberShape(string? type, string member) =>
        type is not null && Types.TryGetValue(type, out var members) && members.TryGetValue(member, out var shape) ? shape : null;

    /// <summary>The <c>declarations</c> object, keys sorted.</summary>
    public void WriteTo(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("parameters");
        writer.WriteStartObject();
        foreach (var id in SortedKeys(Parameters))
        {
            var definition = Parameters[id];
            writer.WritePropertyName(id);
            writer.WriteStartObject();
            writer.WriteString("key", definition.Key);
            writer.WriteString("kind", definition.Kind);
            if (definition.Spec is not null) writer.WriteString("spec", definition.Spec);
            if (definition.StorageType is not null) writer.WriteString("storageType", definition.StorageType);
            if (definition.Value is not null) writer.WriteString("value", definition.Value);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
        writer.WritePropertyName("types");
        writer.WriteStartObject();
        foreach (var type in SortedKeys(Types))
        {
            writer.WritePropertyName(type);
            writer.WriteStartObject();
            var members = Types[type];
            foreach (var member in SortedKeys(members))
                writer.WriteString(member, members[member]);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static List<string> SortedKeys<T>(Dictionary<string, T> map)
    {
        var keys = new List<string>(map.Keys);
        keys.Sort(string.CompareOrdinal);
        return keys;
    }

    /// <summary>
    /// Read <c>declarations</c>. With <paramref name="problems"/> each fault is added to it and what is wrong is left
    /// out; without, the first fault throws.
    /// </summary>
    /// <exception cref="JsonException">A fault, when <paramref name="problems"/> is null.</exception>
    public static Declarations Read(JsonElement element, List<string>? problems)
    {
        var types = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var parameters = new Dictionary<string, ParameterDefinition>(StringComparer.Ordinal);
        var result = new Declarations(types, parameters);

        if (element.ValueKind != JsonValueKind.Object)
        {
            Fail(problems, $"declarations is {Json.KindName(element.ValueKind)}; it must be an object.");
            return result;
        }

        Duplicates(element, "$['declarations']", problems);
        var count = new ShapeCount();
        foreach (var section in element.EnumerateObject())
        {
            switch (section.Name)
            {
                case "parameters":
                    ReadParameters(section.Value, parameters, problems, count);
                    break;
                case "types":
                    ReadTypes(section.Value, types, problems, count);
                    break;
                default:
                    Fail(problems, $"declarations has a member '{section.Name}'; its members are parameters and types.");
                    break;
            }
        }

        return result;
    }

    /// <summary>How many shapes have been read, against <see cref="CaptureLimits.MaxDeclaredShapes"/>.</summary>
    private sealed class ShapeCount
    {
        private int _count;

        /// <summary>False, with the fault, once there are more than the limit; reading then stops.</summary>
        public bool Take(List<string>? problems)
        {
            if (++_count <= CaptureLimits.MaxDeclaredShapes) return true;
            Fail(problems, $"declarations holds more than {CaptureLimits.MaxDeclaredShapes} shapes, the most a reader takes (docs/FORMAT.md, \"Limits\").");
            return false;
        }
    }

    /// <summary>
    /// The shape at <paramref name="where"/>, or null with the fault: not text in the grammar, or longer than
    /// <see cref="CaptureLimits.MaxShapeLength"/>, which the fault says without quoting all of it.
    /// </summary>
    private static string? Shape(JsonElement value, string where, List<string>? problems)
    {
        var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : null;
        if (text is { Length: > CaptureLimits.MaxShapeLength })
        {
            Fail(problems, $"{where} is a shape of {text.Length} characters; a shape is at most {CaptureLimits.MaxShapeLength} (docs/FORMAT.md, \"Limits\").");
            return null;
        }

        if (Shapes.IsValid(text)) return text;
        Fail(problems, $"{where} is {Json.Excerpt(value)}, which is not a shape.");
        return null;
    }

    private static void ReadTypes(JsonElement element, Dictionary<string, Dictionary<string, string>> types, List<string>? problems, ShapeCount count)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            Fail(problems, $"declarations.types is {Json.KindName(element.ValueKind)}; it must be an object.");
            return;
        }

        Duplicates(element, "$['declarations']['types']", problems);
        foreach (var type in element.EnumerateObject())
        {
            var where = $"declarations.types['{type.Name}']";
            if (type.Value.ValueKind != JsonValueKind.Object)
            {
                Fail(problems, $"{where} is {Json.KindName(type.Value.ValueKind)}; it must be an object of member shapes.");
                continue;
            }

            if (!types.TryGetValue(type.Name, out var members))
                types[type.Name] = members = new Dictionary<string, string>(StringComparer.Ordinal);
            Duplicates(type.Value, $"$['declarations']['types']['{type.Name}']", problems);

            foreach (var member in type.Value.EnumerateObject())
            {
                if (!count.Take(problems)) return;
                if (Shape(member.Value, $"{where}['{member.Name}']", problems) is { } shape)
                    members[member.Name] = shape;
            }
        }
    }

    private static void ReadParameters(JsonElement element, Dictionary<string, ParameterDefinition> parameters, List<string>? problems, ShapeCount count)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            Fail(problems, $"declarations.parameters is {Json.KindName(element.ValueKind)}; it must be an object.");
            return;
        }

        Duplicates(element, "$['declarations']['parameters']", problems);
        foreach (var entry in element.EnumerateObject())
        {
            if (!count.Take(problems)) return;
            var where = $"declarations.parameters['{entry.Name}']";
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                Fail(problems, $"{where} is {Json.KindName(entry.Value.ValueKind)}; it must be an object.");
                continue;
            }

            Duplicates(entry.Value, $"$['declarations']['parameters']['{entry.Name}']", problems);
            var kind = Json.Text(Json.Get(entry.Value, "kind"));
            var key = Json.Text(Json.Get(entry.Value, "key"));
            var storageType = Json.Get(entry.Value, "storageType");
            var spec = Json.Get(entry.Value, "spec");
            var value = Json.Get(entry.Value, "value");
            var ok = true;
            if (kind is null)
            {
                Fail(problems, $"{where} has no kind; it must be non-empty text.");
                ok = false;
            }

            if (key is null)
            {
                Fail(problems, $"{where} has no key; it must be non-empty text.");
                ok = false;
            }

            if (kind is not null && key is not null && ParameterDefinition.IdOf(kind, key) is var id && id != entry.Name)
            {
                Fail(problems, $"{where} defines {kind} '{key}', whose id is '{id}'.");
                ok = false;
            }

            if (storageType.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.String))
            {
                Fail(problems, $"{where}.storageType is {Json.KindName(storageType.ValueKind)}; it must be text.");
                ok = false;
            }

            if (spec.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.String))
            {
                Fail(problems, $"{where}.spec is {Json.KindName(spec.ValueKind)}; it must be text.");
                ok = false;
            }

            string? shape = null;
            if (value.ValueKind != JsonValueKind.Undefined)
            {
                shape = Shape(value, $"{where}.value", problems);
                if (shape is null) ok = false;
            }

            if (!ok) continue;
            parameters[entry.Name] = new ParameterDefinition(kind!, key!,
                storageType.ValueKind == JsonValueKind.String ? storageType.GetString() : null,
                spec.ValueKind == JsonValueKind.String ? spec.GetString() : null,
                shape);
        }
    }

    private static void Fail(List<string>? problems, string message)
    {
        if (problems is null) throw new JsonException(message);
        problems.Add(message);
    }

    /// <summary>
    /// A repeated key, reported as the validator reports one elsewhere. Only when problems are collected: a reader
    /// takes the last copy, as the deserializer does everywhere else.
    /// </summary>
    private static void Duplicates(JsonElement element, string path, List<string>? problems)
    {
        if (problems is null) return;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Add(property.Name)) problems.Add($"duplicate key '{property.Name}' in {path}.");
        }
    }
}

/// <summary>
/// Derives <see cref="Declarations"/> from version 1 content, node by node and shape by shape, in any order
/// (docs/SCHEMA-V2-DESIGN.md, "How declarations are derived"). Keeps only the declarations, not the content.
/// </summary>
internal sealed class DeclarationsBuilder
{
    private readonly Dictionary<string, Dictionary<string, string?>> _places = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ParameterEvidence> _parameters = new(StringComparer.Ordinal);

    /// <summary>A node in the expanded (version 1) form.</summary>
    public void ObserveNode(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object) return;

        ObserveMembers(Json.Text(Json.Get(node, "class")), Json.Get(node, "members"));
        var parameters = Json.Get(node, "parameters");
        if (parameters.ValueKind != JsonValueKind.Array) return;
        foreach (var parameter in parameters.EnumerateArray())
            ObserveParameter(parameter);
    }

    /// <summary>A geometry entry in the expanded (version 1) form.</summary>
    public void ObserveShape(JsonElement shape) =>
        CaptureValueWalk.Primitives(shape, primitive => ObserveMembers(Json.Text(Json.Get(primitive, "type")), Json.Get(primitive, "members")));

    public Declarations Build()
    {
        var types = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var place in _places)
        {
            var members = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var member in place.Value)
            {
                if (member.Value is { } shape && shape != Shapes.Any)
                    members[member.Key] = Shapes.Finish(shape);
            }

            if (members.Count > 0) types[place.Key] = members;
        }

        var parameters = new Dictionary<string, ParameterDefinition>(StringComparer.Ordinal);
        foreach (var pair in _parameters)
        {
            var evidence = pair.Value;
            if (evidence.Identities > 1) continue; // two identities give one id: no definition

            var value = evidence.Value is { } shape && shape != Shapes.Any ? Shapes.Finish(shape) : null;
            parameters[pair.Key] = new ParameterDefinition(evidence.Kind, evidence.Key,
                evidence.StorageType.Majority(), evidence.Spec.Majority(), value);
        }

        return new Declarations(types, parameters);
    }

    private void ObserveMembers(string? type, JsonElement members)
    {
        if (members.ValueKind != JsonValueKind.Object) return;

        Dictionary<string, string?>? place = null;
        if (type is not null && !_places.TryGetValue(type, out place))
            _places[type] = place = new Dictionary<string, string?>(StringComparer.Ordinal);

        foreach (var member in members.EnumerateObject())
        {
            if (place is not null)
            {
                place.TryGetValue(member.Name, out var joined);
                place[member.Name] = Shapes.Join(joined, Shapes.Of(member.Value));
            }

            ObserveChildren(member.Value);
        }
    }

    /// <summary>Every object below <paramref name="value"/>, bare or tagged, has its members in its own type's context.</summary>
    private void ObserveChildren(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return;

        var members = Json.Get(value, "members");
        if (members.ValueKind == JsonValueKind.Object)
        {
            var type = Json.Get(value, "kind") is { ValueKind: JsonValueKind.String } kind && kind.GetString() == "object"
                ? Json.Text(Json.Get(value, "typeName"))
                : null;
            if (type is not null)
            {
                ObserveMembers(type, members);
            }
            else
            {
                foreach (var member in members.EnumerateObject()) ObserveChildren(member.Value);
            }
        }

        var items = Json.Get(value, "items");
        if (items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray()) ObserveChildren(item);
        }

        var entries = Json.Get(value, "entries");
        if (entries.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in entries.EnumerateObject()) ObserveChildren(entry.Value);
        }
    }

    private void ObserveParameter(JsonElement parameter)
    {
        if (parameter.ValueKind != JsonValueKind.Object) return;

        var value = Json.Get(parameter, "value");
        ObserveChildren(value);

        if (Json.Text(Json.Get(parameter, "kind")) is not { } kind || Json.Text(Json.Get(parameter, "key")) is not { } key)
            return;

        var id = ParameterDefinition.IdOf(kind, key);
        if (!_parameters.TryGetValue(id, out var evidence))
            _parameters[id] = evidence = new ParameterEvidence(kind, key);
        else if (evidence.Kind != kind || evidence.Key != key)
            evidence.Identities = 2;

        evidence.StorageType.Add(Json.Get(parameter, "storageType"));
        evidence.Spec.Add(Json.Get(parameter, "spec"));
        if (value.ValueKind != JsonValueKind.Undefined)
            evidence.Value = Shapes.Join(evidence.Value, Shapes.Of(value));
    }

    private sealed class ParameterEvidence(string kind, string key)
    {
        public string Kind { get; } = kind;
        public string Key { get; } = key;
        public int Identities { get; set; } = 1;
        public TextCount StorageType { get; } = new();
        public TextCount Spec { get; } = new();
        public string? Value { get; set; }
    }

    /// <summary>How often each text, and absence, was seen for one field.</summary>
    private sealed class TextCount
    {
        private readonly Dictionary<string, int> _texts = new(StringComparer.Ordinal);
        private int _absent;

        /// <summary>Anything that is neither absent nor text is not counted: it never becomes the definition's.</summary>
        public void Add(JsonElement field)
        {
            if (field.ValueKind == JsonValueKind.Undefined)
            {
                _absent++;
            }
            else if (field.ValueKind == JsonValueKind.String)
            {
                var text = field.GetString()!;
                _texts.TryGetValue(text, out var count);
                _texts[text] = count + 1;
            }
        }

        /// <summary>The most frequent; a tie goes to absence, then to the ordinally smallest text. Null is absence.</summary>
        public string? Majority()
        {
            var best = _absent;
            var any = _absent > 0;
            string? chosen = null;
            foreach (var pair in _texts)
            {
                if (!any || pair.Value > best
                         || (pair.Value == best && chosen is not null && string.CompareOrdinal(pair.Key, chosen) < 0))
                {
                    best = pair.Value;
                    chosen = pair.Key;
                    any = true;
                }
            }

            return chosen;
        }
    }
}

/// <summary>The places of a geometry entry that hold values: the curve of each edge, the surface of each face, each primitive.</summary>
internal static class CaptureValueWalk
{
    public static void Primitives(JsonElement shape, Action<JsonElement> visit)
    {
        if (shape.ValueKind != JsonValueKind.Object) return;

        var solids = Json.Get(shape, "solids");
        if (solids.ValueKind == JsonValueKind.Array)
        {
            foreach (var solid in solids.EnumerateArray())
            {
                if (solid.ValueKind != JsonValueKind.Object) continue;
                Each(Json.Get(solid, "edges"), "curve", visit);
                Each(Json.Get(solid, "faces"), "surface", visit);
            }
        }

        var primitives = Json.Get(shape, "primitives");
        if (primitives.ValueKind != JsonValueKind.Array) return;
        foreach (var primitive in primitives.EnumerateArray())
        {
            if (primitive.ValueKind == JsonValueKind.Object) visit(primitive);
        }
    }

    private static void Each(JsonElement list, string name, Action<JsonElement> visit)
    {
        if (list.ValueKind != JsonValueKind.Array) return;
        foreach (var item in list.EnumerateArray())
        {
            if (Json.Get(item, name) is { ValueKind: JsonValueKind.Object } primitive) visit(primitive);
        }
    }
}

/// <summary>
/// Writes expanded (version 1) nodes and geometry entries in the version 2 encoding, keys sorted, against one set of
/// <see cref="Declarations"/>. Output is compact; the layout is applied around it.
/// </summary>
/// <remarks>
/// A JSON <c>null</c> where a value object belongs has no version 2 encoding, since <c>null</c> is the null value
/// there: it throws (docs/SCHEMA-V2-DESIGN.md, open question 5). So does a value without a text <c>kind</c>.
/// </remarks>
internal sealed class DeclaredValueEncoder(Declarations declarations)
{
    public Declarations Declarations { get; } = declarations;

    /// <param name="writer">The output.</param>
    /// <param name="node">The node, expanded.</param>
    /// <param name="extraName">One more property of the node, as <see cref="CanonicalJsonStreamWriter.WriteSorted(Utf8JsonWriter, JsonElement, string?, JsonElement)"/> takes it; null for none.</param>
    /// <param name="extraValue">Its value.</param>
    /// <param name="asRow">Write it as a row of its class's table: without its <c>class</c>, which is the table's name.</param>
    public void Node(Utf8JsonWriter writer, JsonElement node, string? extraName = null, JsonElement extraValue = default, bool asRow = false)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            CanonicalJsonStreamWriter.WriteSorted(writer, node, extraName, extraValue);
            return;
        }

        var type = Json.Text(Json.Get(node, "class"));
        var properties = new List<KeyValuePair<string, JsonElement>>();
        foreach (var property in node.EnumerateObject())
        {
            if (asRow && property.Name == "class") continue;
            properties.Add(new KeyValuePair<string, JsonElement>(property.Name, property.Value));
        }

        if (extraName is not null) properties.Add(new KeyValuePair<string, JsonElement>(extraName, extraValue));
        properties.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

        writer.WriteStartObject();
        for (var i = 0; i < properties.Count; i++)
        {
            var name = properties[i].Key;
            var value = properties[i].Value;
            if (i > 0 && name == properties[i - 1].Key)
                throw new ArgumentException($"An item with the same key has already been added. Key: {name}");

            writer.WritePropertyName(name);
            if (name == "members" && value.ValueKind == JsonValueKind.Object)
            {
                Members(writer, type, value);
            }
            else if (name == "parameters" && value.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (var parameter in value.EnumerateArray()) Parameter(writer, parameter);
                writer.WriteEndArray();
            }
            else
            {
                CanonicalJsonStreamWriter.WriteSorted(writer, value);
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>A geometry entry, expanded.</summary>
    public void Shape(Utf8JsonWriter writer, JsonElement shape)
    {
        if (shape.ValueKind != JsonValueKind.Object)
        {
            CanonicalJsonStreamWriter.WriteSorted(writer, shape);
            return;
        }

        writer.WriteStartObject();
        foreach (var property in Json.Sorted(shape))
        {
            writer.WritePropertyName(property.Name);
            if (property.Name == "solids" && property.Value.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (var solid in property.Value.EnumerateArray()) Solid(writer, solid);
                writer.WriteEndArray();
            }
            else if (property.Name == "primitives" && property.Value.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (var primitive in property.Value.EnumerateArray()) Primitive(writer, primitive);
                writer.WriteEndArray();
            }
            else
            {
                CanonicalJsonStreamWriter.WriteSorted(writer, property.Value);
            }
        }

        writer.WriteEndObject();
    }

    private void Solid(Utf8JsonWriter writer, JsonElement solid)
    {
        if (solid.ValueKind != JsonValueKind.Object)
        {
            CanonicalJsonStreamWriter.WriteSorted(writer, solid);
            return;
        }

        writer.WriteStartObject();
        foreach (var property in Json.Sorted(solid))
        {
            writer.WritePropertyName(property.Name);
            if (property.Name is "edges" or "faces" && property.Value.ValueKind == JsonValueKind.Array)
            {
                var inner = property.Name == "edges" ? "curve" : "surface";
                writer.WriteStartArray();
                foreach (var item in property.Value.EnumerateArray()) Holder(writer, item, inner);
                writer.WriteEndArray();
            }
            else
            {
                CanonicalJsonStreamWriter.WriteSorted(writer, property.Value);
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>An edge or a face: the object that holds a primitive under <paramref name="inner"/>.</summary>
    private void Holder(Utf8JsonWriter writer, JsonElement holder, string inner)
    {
        if (holder.ValueKind != JsonValueKind.Object)
        {
            CanonicalJsonStreamWriter.WriteSorted(writer, holder);
            return;
        }

        writer.WriteStartObject();
        foreach (var property in Json.Sorted(holder))
        {
            writer.WritePropertyName(property.Name);
            if (property.Name == inner)
                Primitive(writer, property.Value);
            else
                CanonicalJsonStreamWriter.WriteSorted(writer, property.Value);
        }

        writer.WriteEndObject();
    }

    private void Primitive(Utf8JsonWriter writer, JsonElement primitive)
    {
        if (Json.Get(primitive, "members") is not { ValueKind: JsonValueKind.Object })
        {
            CanonicalJsonStreamWriter.WriteSorted(writer, primitive);
            return;
        }

        var type = Json.Text(Json.Get(primitive, "type"));
        writer.WriteStartObject();
        foreach (var property in Json.Sorted(primitive))
        {
            writer.WritePropertyName(property.Name);
            if (property.Name == "members")
                Members(writer, type, property.Value);
            else
                CanonicalJsonStreamWriter.WriteSorted(writer, property.Value);
        }

        writer.WriteEndObject();
    }

    private void Members(Utf8JsonWriter writer, string? type, JsonElement members)
    {
        writer.WriteStartObject();
        foreach (var member in Json.Sorted(members))
        {
            writer.WritePropertyName(member.Name);
            Value(writer, member.Value, Declarations.MemberShape(type, member.Name));
        }

        writer.WriteEndObject();
    }

    private void Parameter(Utf8JsonWriter writer, JsonElement parameter)
    {
        if (parameter.ValueKind != JsonValueKind.Object)
            throw new JsonException("A parameter is not an object.");

        JsonElement kind = default, key = default, storageType = default, spec = default, value = default, display = default;
        var compact = true;
        var count = 0;
        foreach (var property in parameter.EnumerateObject())
        {
            count++;
            switch (property.Name)
            {
                case "kind": kind = property.Value; break;
                case "key": key = property.Value; break;
                case "storageType": storageType = property.Value; break;
                case "spec": spec = property.Value; break;
                case "value": value = property.Value; break;
                case "display": display = property.Value; break;
                default: compact = false; break;
            }
        }

        var kindText = Json.Text(kind);
        var keyText = Json.Text(key);
        ParameterDefinition? definition = null;
        var id = kindText is not null && keyText is not null ? ParameterDefinition.IdOf(kindText, keyText) : null;
        compact = compact
                  && id is not null
                  && Declarations.Parameters.TryGetValue(id, out definition)
                  && definition.Kind == kindText && definition.Key == keyText
                  && count == Present(kind, key, storageType, spec, value, display) // no field twice
                  && value.ValueKind != JsonValueKind.Undefined
                  && SameText(storageType, definition.StorageType)
                  && SameText(spec, definition.Spec)
                  && display.ValueKind is JsonValueKind.Undefined or JsonValueKind.String;

        if (compact)
        {
            writer.WriteStartArray();
            writer.WriteStringValue(id);
            Value(writer, value, definition!.Value);
            if (display.ValueKind == JsonValueKind.String) display.WriteTo(writer);
            writer.WriteEndArray();
            return;
        }

        writer.WriteStartObject();
        foreach (var property in Json.Sorted(parameter))
        {
            writer.WritePropertyName(property.Name);
            if (property.Name == "value")
                Value(writer, property.Value, null);
            else
                CanonicalJsonStreamWriter.WriteSorted(writer, property.Value);
        }

        writer.WriteEndObject();
    }

    private static int Present(params JsonElement[] fields)
    {
        var count = 0;
        foreach (var field in fields)
        {
            if (field.ValueKind != JsonValueKind.Undefined) count++;
        }

        return count;
    }

    /// <summary>Absent equals null; text equals the same text; anything else equals nothing.</summary>
    private static bool SameText(JsonElement field, string? definition) => field.ValueKind switch
    {
        JsonValueKind.Undefined => definition is null,
        JsonValueKind.String => definition is not null && field.GetString() == definition,
        _ => false
    };

    /// <summary>A value at a place whose declaration is <paramref name="shape"/> (null for none).</summary>
    public void Value(Utf8JsonWriter writer, JsonElement value, string? shape)
    {
        if (value.ValueKind == JsonValueKind.Null)
            throw new JsonException("A value is null; every value is an object with a kind.");
        if (value.ValueKind != JsonValueKind.Object)
            throw new JsonException($"A value is {Json.KindName(value.ValueKind)}; every value is an object with a kind.");

        var fields = ValueFields.Of(value);
        if (fields.Kind is null)
            throw new JsonException("A value has no kind, or one that is not text.");

        if (fields.Kind == ValueKinds.Null && fields.Count == 1)
        {
            writer.WriteNullValue();
            return;
        }

        if (shape is not null && shape != Shapes.Any && Shapes.Of(value, fields) is { } have && Shapes.Fits(have, shape)
            && Bare(writer, fields, shape))
        {
            return;
        }

        Tagged(writer, value, fields);
    }

    /// <summary>Writes the bare form, or nothing and false when it would read as tagged: the escape.</summary>
    private bool Bare(Utf8JsonWriter writer, ValueFields fields, string shape)
    {
        switch (shape)
        {
            case Shapes.Double: fields.AsDouble.WriteTo(writer); return true;
            case Shapes.Int: fields.AsInteger.WriteTo(writer); return true;
            case Shapes.Bool: fields.AsBool.WriteTo(writer); return true;
            case Shapes.String or Shapes.TypeId: fields.AsString.WriteTo(writer); return true;
            case Shapes.Ref or Shapes.Geometry: fields.Ref.WriteTo(writer); return true;
        }

        if (shape.StartsWith(Shapes.EnumHead, StringComparison.Ordinal))
        {
            fields.AsString.WriteTo(writer);
            return true;
        }

        if (shape.StartsWith(Shapes.ObjectHead, StringComparison.Ordinal))
        {
            if (Json.Has(fields.Members, "kind")) return false;
            Members(writer, shape.Substring(Shapes.ObjectHead.Length), fields.Members);
            return true;
        }

        var head = Shapes.ContainerHead(shape)!;
        var item = Shapes.Item(shape, head);
        if (head == Shapes.MapHead)
        {
            if (Json.Has(fields.Entries, "kind")) return false;
            writer.WriteStartObject();
            foreach (var entry in Json.Sorted(fields.Entries))
            {
                writer.WritePropertyName(entry.Name);
                Value(writer, entry.Value, item);
            }

            writer.WriteEndObject();
            return true;
        }

        writer.WriteStartArray();
        foreach (var child in fields.Items.EnumerateArray()) Value(writer, child, item);
        writer.WriteEndArray();
        return true;
    }

    /// <summary>The version 1 object, its children encoded in turn: members by its type, items and entries undeclared.</summary>
    private void Tagged(Utf8JsonWriter writer, JsonElement value, ValueFields fields)
    {
        var type = fields.Kind == "object" ? Json.Text(fields.TypeName) : null;
        writer.WriteStartObject();
        foreach (var property in Json.Sorted(value))
        {
            writer.WritePropertyName(property.Name);
            switch (property.Name)
            {
                case "members" when property.Value.ValueKind == JsonValueKind.Object:
                    Members(writer, type, property.Value);
                    break;
                case "items" when property.Value.ValueKind == JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var child in property.Value.EnumerateArray()) Value(writer, child, null);
                    writer.WriteEndArray();
                    break;
                case "entries" when property.Value.ValueKind == JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var entry in Json.Sorted(property.Value))
                    {
                        writer.WritePropertyName(entry.Name);
                        Value(writer, entry.Value, null);
                    }

                    writer.WriteEndObject();
                    break;
                default:
                    CanonicalJsonStreamWriter.WriteSorted(writer, property.Value);
                    break;
            }
        }

        writer.WriteEndObject();
    }
}

/// <summary>
/// Writes version 2 nodes and geometry entries back in the expanded (version 1) form, in the order of the document,
/// against one set of <see cref="Declarations"/>. A value that is not encoded is copied as it is, so on a version 1
/// file without nulls this is the identity.
/// </summary>
/// <remarks>
/// With a list of problems, a bare value that cannot be decoded is reported with its path and written as the null
/// value, and a compact parameter that cannot be decoded is reported and left out, so that every other check can
/// still run. Without one, the first of them throws <see cref="JsonException"/>.
/// </remarks>
internal sealed class DeclaredValueDecoder(Declarations declarations, List<string>? problems)
{
    private readonly StringBuilder _path = new();

    public Declarations Declarations { get; } = declarations;

    /// <param name="writer">The output.</param>
    /// <param name="node">The node as written.</param>
    /// <param name="where">Its path for problems, such as <c>nodes['k']</c> or <c>tables['C']['k']</c>.</param>
    /// <param name="rowClass">For a row of a class table, the table's name, written first as the node's <c>class</c>; null for a node of <c>nodes</c>.</param>
    /// <remarks>A row that has a <c>class</c> of its own is reported, or throws without a list of problems, and its own is not written.</remarks>
    public void Node(Utf8JsonWriter writer, JsonElement node, string where, string? rowClass = null)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            if (rowClass is not null)
            {
                // Reported here, in place; what is left is a null node, which the model takes and validation reports.
                Fail($"{where} is {Json.KindName(node.ValueKind)}; a row is an object.");
                writer.WriteNullValue();
                return;
            }

            node.WriteTo(writer);
            return;
        }

        _path.Clear().Append(where);
        var type = rowClass ?? Json.Text(Json.Get(node, "class"));
        writer.WriteStartObject();
        if (rowClass is not null) writer.WriteString("class", rowClass);
        foreach (var property in node.EnumerateObject())
        {
            if (rowClass is not null && property.Name == "class")
            {
                Fail($"{where} has a member 'class'; a row's class is the name of its table.");
                continue;
            }

            writer.WritePropertyName(property.Name);
            if (property.Name == "members" && property.Value.ValueKind == JsonValueKind.Object)
            {
                var mark = Push(".members");
                Members(writer, type, property.Value);
                Pop(mark);
            }
            else if (property.Name == "parameters" && property.Value.ValueKind == JsonValueKind.Array)
            {
                Parameters(writer, property.Value);
            }
            else
            {
                property.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>A geometry entry as written; <paramref name="where"/> as for <see cref="Node"/>.</summary>
    public void Shape(Utf8JsonWriter writer, JsonElement shape, string where)
    {
        if (shape.ValueKind != JsonValueKind.Object)
        {
            shape.WriteTo(writer);
            return;
        }

        _path.Clear().Append(where);
        writer.WriteStartObject();
        foreach (var property in shape.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            if (property.Name == "solids" && property.Value.ValueKind == JsonValueKind.Array)
            {
                var index = 0;
                writer.WriteStartArray();
                foreach (var solid in property.Value.EnumerateArray())
                {
                    var mark = _path.Length; _path.Append(".solids[").Append(index++).Append(']');
                    Solid(writer, solid);
                    Pop(mark);
                }

                writer.WriteEndArray();
            }
            else if (property.Name == "primitives" && property.Value.ValueKind == JsonValueKind.Array)
            {
                var index = 0;
                writer.WriteStartArray();
                foreach (var primitive in property.Value.EnumerateArray())
                {
                    var mark = _path.Length; _path.Append(".primitives[").Append(index++).Append(']');
                    Primitive(writer, primitive);
                    Pop(mark);
                }

                writer.WriteEndArray();
            }
            else
            {
                property.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    private void Solid(Utf8JsonWriter writer, JsonElement solid)
    {
        if (solid.ValueKind != JsonValueKind.Object)
        {
            solid.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        foreach (var property in solid.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            if (property.Name is "edges" or "faces" && property.Value.ValueKind == JsonValueKind.Array)
            {
                var inner = property.Name == "edges" ? "curve" : "surface";
                var index = 0;
                writer.WriteStartArray();
                foreach (var holder in property.Value.EnumerateArray())
                {
                    var mark = _path.Length; _path.Append(".").Append(property.Name).Append('[').Append(index++).Append(']');
                    Holder(writer, holder, inner);
                    Pop(mark);
                }

                writer.WriteEndArray();
            }
            else
            {
                property.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    private void Holder(Utf8JsonWriter writer, JsonElement holder, string inner)
    {
        if (holder.ValueKind != JsonValueKind.Object)
        {
            holder.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        foreach (var property in holder.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            if (property.Name == inner)
            {
                var mark = _path.Length; _path.Append(".").Append(inner);
                Primitive(writer, property.Value);
                Pop(mark);
            }
            else
            {
                property.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    private void Primitive(Utf8JsonWriter writer, JsonElement primitive)
    {
        if (Json.Get(primitive, "members") is not { ValueKind: JsonValueKind.Object })
        {
            primitive.WriteTo(writer);
            return;
        }

        var type = Json.Text(Json.Get(primitive, "type"));
        writer.WriteStartObject();
        foreach (var property in primitive.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            if (property.Name == "members" && property.Value.ValueKind == JsonValueKind.Object)
            {
                var mark = Push(".members");
                Members(writer, type, property.Value);
                Pop(mark);
            }
            else
            {
                property.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>The members of an object, with the path at the object's <c>.members</c>.</summary>
    private void Members(Utf8JsonWriter writer, string? type, JsonElement members)
    {
        writer.WriteStartObject();
        foreach (var member in members.EnumerateObject())
        {
            writer.WritePropertyName(member.Name);
            var mark = _path.Length; _path.Append("['").Append(member.Name).Append("']");
            Value(writer, member.Value, Declarations.MemberShape(type, member.Name));
            Pop(mark);
        }

        writer.WriteEndObject();
    }

    private void Parameters(Utf8JsonWriter writer, JsonElement parameters)
    {
        writer.WriteStartArray();
        var index = 0;
        foreach (var entry in parameters.EnumerateArray())
        {
            var mark = _path.Length; _path.Append(".parameters[").Append(index++).Append(']');
            Parameter(writer, entry);
            Pop(mark);
        }

        writer.WriteEndArray();
    }

    private void Parameter(Utf8JsonWriter writer, JsonElement entry)
    {
        if (entry.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in entry.EnumerateObject())
            {
                writer.WritePropertyName(property.Name);
                if (property.Name == "value")
                {
                    var at = Push(".value");
                    Value(writer, property.Value, null);
                    Pop(at);
                }
                else
                {
                    property.Value.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
            return;
        }

        if (entry.ValueKind != JsonValueKind.Array)
        {
            entry.WriteTo(writer);
            return;
        }

        var length = entry.GetArrayLength();
        if (length is < 2 or > 3)
        {
            Fail($"{_path} has {length} elements; a compact parameter is [id, value] or [id, value, display].");
            return;
        }

        JsonElement id = default, value = default, display = default;
        var i = 0;
        foreach (var item in entry.EnumerateArray())
        {
            if (i == 0) id = item;
            else if (i == 1) value = item;
            else display = item;
            i++;
        }

        if (id.ValueKind != JsonValueKind.String)
        {
            Fail($"{_path} starts with {Json.KindName(id.ValueKind)}; a compact parameter starts with the id of a definition.");
            return;
        }

        if (!Declarations.Parameters.TryGetValue(id.GetString()!, out var definition))
        {
            Fail($"{_path} names '{id.GetString()}', which has no definition in declarations.parameters.");
            return;
        }

        writer.WriteStartObject();
        writer.WriteString("kind", definition.Kind);
        writer.WriteString("key", definition.Key);
        if (definition.StorageType is not null) writer.WriteString("storageType", definition.StorageType);
        if (definition.Spec is not null) writer.WriteString("spec", definition.Spec);
        writer.WritePropertyName("value");
        var mark = Push(".value");
        Value(writer, value, definition.Value);
        Pop(mark);
        if (length == 3)
        {
            if (display.ValueKind == JsonValueKind.String)
            {
                writer.WritePropertyName("display");
                display.WriteTo(writer);
            }
            else
            {
                Fail($"{_path} has {Json.KindName(display.ValueKind)} as its third element; it must be the display text.");
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>A value at a place whose declaration is <paramref name="shape"/> (null for none).</summary>
    private void Value(Utf8JsonWriter writer, JsonElement value, string? shape)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            WriteNullValue(writer);
            return;
        }

        if (value.ValueKind == JsonValueKind.Object && Json.Has(value, "kind"))
        {
            Tagged(writer, value);
            return;
        }

        if (shape is null || shape == Shapes.Any)
        {
            Fail($"{_path} is a bare {Kind(value)}, but no shape is declared there.");
            WriteNullValue(writer);
            return;
        }

        if (!Bare(writer, value, shape))
        {
            Fail($"{_path} is a bare {Kind(value)}, which does not fit its shape '{shape}'.");
            WriteNullValue(writer);
        }
    }

    private static string Kind(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Object => "object",
        JsonValueKind.Array => "array",
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        _ => "boolean"
    };

    private static string Kind(JsonElement value) => Kind(value.ValueKind);

    private static void WriteNullValue(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteString("kind", ValueKinds.Null);
        writer.WriteEndObject();
    }

    /// <summary>Writes the expanded value, or nothing and false when the JSON does not fit the shape.</summary>
    private bool Bare(Utf8JsonWriter writer, JsonElement value, string shape)
    {
        var json = value.ValueKind;
        switch (shape)
        {
            case Shapes.Double or Shapes.Int:
                // What the model can hold: an int in a long, a double that is finite. A bare non-finite is never
                // written (it is tagged), and 1e400 is no double.
                if (json != JsonValueKind.Number) return false;
                if (shape == Shapes.Int ? !value.TryGetInt64(out _)
                        : !value.TryGetDouble(out var number) || double.IsNaN(number) || double.IsInfinity(number))
                {
                    return false;
                }

                writer.WriteStartObject();
                writer.WriteString("kind", shape);
                writer.WritePropertyName(shape == Shapes.Double ? "asDouble" : "asInteger");
                value.WriteTo(writer);
                writer.WriteEndObject();
                return true;
            case Shapes.Bool:
                if (json is not (JsonValueKind.True or JsonValueKind.False)) return false;
                writer.WriteStartObject();
                writer.WriteString("kind", shape);
                writer.WritePropertyName("asBool");
                value.WriteTo(writer);
                writer.WriteEndObject();
                return true;
            case Shapes.String or Shapes.TypeId or Shapes.Ref or Shapes.Geometry:
                if (json != JsonValueKind.String) return false;
                writer.WriteStartObject();
                writer.WriteString("kind", shape);
                writer.WritePropertyName(shape is Shapes.Ref or Shapes.Geometry ? "ref" : "asString");
                value.WriteTo(writer);
                writer.WriteEndObject();
                return true;
        }

        if (shape.StartsWith(Shapes.EnumHead, StringComparison.Ordinal))
        {
            if (json != JsonValueKind.String) return false;
            writer.WriteStartObject();
            writer.WriteString("kind", "enum");
            writer.WriteString("typeName", shape.Substring(Shapes.EnumHead.Length));
            writer.WritePropertyName("asString");
            value.WriteTo(writer);
            writer.WriteEndObject();
            return true;
        }

        if (shape.StartsWith(Shapes.ObjectHead, StringComparison.Ordinal))
        {
            if (json != JsonValueKind.Object) return false;
            var type = shape.Substring(Shapes.ObjectHead.Length);
            writer.WriteStartObject();
            writer.WriteString("kind", "object");
            writer.WriteString("typeName", type);
            writer.WritePropertyName("members");
            var mark = Push(".members");
            Members(writer, type, value);
            Pop(mark);
            writer.WriteEndObject();
            return true;
        }

        var head = Shapes.ContainerHead(shape)!;
        var item = Shapes.Item(shape, head);
        if (head == Shapes.MapHead)
        {
            if (json != JsonValueKind.Object) return false;
            writer.WriteStartObject();
            writer.WriteString("kind", "map");
            writer.WritePropertyName("entries");
            Entries(writer, value, item);
            writer.WriteEndObject();
            return true;
        }

        if (json != JsonValueKind.Array) return false;
        writer.WriteStartObject();
        writer.WriteString("kind", "list");
        writer.WriteBoolean("ordered", head == Shapes.ListHead);
        writer.WritePropertyName("items");
        Items(writer, value, item);
        writer.WriteEndObject();
        return true;
    }

    private void Tagged(Utf8JsonWriter writer, JsonElement value)
    {
        var type = Json.Get(value, "kind") is { ValueKind: JsonValueKind.String } kind && kind.GetString() == "object"
            ? Json.Text(Json.Get(value, "typeName"))
            : null;

        writer.WriteStartObject();
        foreach (var property in value.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            switch (property.Name)
            {
                case "members" when property.Value.ValueKind == JsonValueKind.Object:
                    var mark = Push(".members");
                    Members(writer, type, property.Value);
                    Pop(mark);
                    break;
                case "items" when property.Value.ValueKind == JsonValueKind.Array:
                    Items(writer, property.Value, null);
                    break;
                case "entries" when property.Value.ValueKind == JsonValueKind.Object:
                    Entries(writer, property.Value, null);
                    break;
                default:
                    property.Value.WriteTo(writer);
                    break;
            }
        }

        writer.WriteEndObject();
    }

    private void Items(Utf8JsonWriter writer, JsonElement items, string? item)
    {
        writer.WriteStartArray();
        var index = 0;
        foreach (var child in items.EnumerateArray())
        {
            var mark = _path.Length; _path.Append(".items[").Append(index++).Append(']');
            Value(writer, child, item);
            Pop(mark);
        }

        writer.WriteEndArray();
    }

    private void Entries(Utf8JsonWriter writer, JsonElement entries, string? item)
    {
        writer.WriteStartObject();
        foreach (var entry in entries.EnumerateObject())
        {
            writer.WritePropertyName(entry.Name);
            var mark = _path.Length; _path.Append(".entries['").Append(entry.Name).Append("']");
            Value(writer, entry.Value, item);
            Pop(mark);
        }

        writer.WriteEndObject();
    }

    /// <summary>Appends to the path of the value at hand, and returns the length to go back to.</summary>
    private int Push(string text)
    {
        var mark = _path.Length;
        _path.Append(text);
        return mark;
    }

    private void Pop(int mark) => _path.Length = mark;

    private void Fail(string message)
    {
        if (problems is null) throw new JsonException(message);
        problems.Add(message);
    }
}
