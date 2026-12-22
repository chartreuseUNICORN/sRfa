// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// Copies the JSON of a capture and changes only what <see cref="GeometryReduction.Reduce"/> leaves out or
/// records. Apart from it, because only that method may need System.Text.Json.
/// </summary>
internal sealed class GeometryReductionWriter
{
    /// <summary>What to write for properties, by name whatever the case, as the deserializer matches them. Null drops one.</summary>
    private sealed class Changes : Dictionary<string, Action<JsonElement>?>
    {
        public Changes() : base(StringComparer.OrdinalIgnoreCase)
        {
        }
    }

    private static readonly HashSet<string> ShapeFields = FieldsOf(typeof(GeometryBlob));
    private static readonly HashSet<string> PlacementFields = FieldsOf(typeof(PlacedShape));
    private static readonly HashSet<string> NodeGeometryFields = FieldsOf(typeof(NodeGeometry));

    private readonly Utf8JsonWriter _writer;
    private readonly Changes _node, _parameter, _value, _leftOut, _shape, _nodeGeometry, _placed;

    private GeometryReductionWriter(Utf8JsonWriter writer, GeometryLevel level)
    {
        _writer = writer;
        Action<JsonElement> empty = _ => Empty();

        _nodeGeometry = new Changes { ["shapes"] = PlacedShapes };
        _placed = new Changes { ["faceMaterials"] = m => { if (IsForEachFace(m)) Empty(); else m.WriteTo(_writer); } };
        _shape = new Changes { ["solids"] = empty, ["meshes"] = empty, ["primitives"] = empty, ["sat"] = null };

        _value = new Changes { ["members"] = v => Map(v, Value), ["items"] = v => List(v, Value), ["entries"] = v => Map(v, Value) };
        _leftOut = new Changes(); // a value that names a shape would name nothing now
        foreach (var same in _value) _leftOut.Add(same.Key, same.Value);
        _leftOut["kind"] = _ => _writer.WriteStringValue(ValueKinds.Denied);
        _leftOut["ref"] = null;
        _leftOut["reason"] = null;
        _parameter = new Changes { ["value"] = Value };

        _node = level == GeometryLevel.Summary
            ? new Changes { ["geometry"] = g => Object(g, _nodeGeometry) }
            : new Changes
            {
                ["geometry"] = null,
                ["members"] = m => Map(m, Value),
                ["parameters"] = p => List(p, v => Object(v, _parameter))
            };
    }

    /// <param name="json">The capture.</param>
    /// <param name="level">Below the level it has.</param>
    /// <param name="types">The part of its type table that is still used.</param>
    /// <param name="warnings">To be put before its own. Gains an entry when unknown fields are lost.</param>
    public static string Write(string json, GeometryLevel level, Dictionary<string, TypeDef>? types, List<string> warnings)
    {
        using var document = JsonDocument.Parse(json);
        if (LostFields(document.RootElement, level) is { Count: > 0 } lost)
            warnings.Add("geometry: fields this version does not know were left out with the shapes they belong to: " + string.Join(", ", lost) + ".");

        using var bytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(bytes, default(JsonWriterOptions).WithRelaxedEscaping()))
            new GeometryReductionWriter(writer, level).Root(document.RootElement, level, types, warnings);

        return Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
    }

    private void Root(JsonElement root, GeometryLevel level, Dictionary<string, TypeDef>? types, List<string> warnings)
    {
        Action writeLevel = () => _writer.WriteStringValue(GeometryLevels.Name(level));
        // rebuildTested is valid only with full geometry: below it the field is dropped.
        var scope = new Changes { ["geometry"] = _ => writeLevel(), ["rebuildTested"] = level == GeometryLevel.Full ? v => v.WriteTo(_writer) : null };

        Action newScope = () =>
        {
            _writer.WriteStartObject();
            _writer.WriteBoolean("allElements", false);
            _writer.WritePropertyName("geometry");
            writeLevel();
            _writer.WriteEndObject();
        };
        Action<JsonElement?> allWarnings = old =>
        {
            _writer.WriteStartArray();
            foreach (var warning in warnings) _writer.WriteStringValue(warning);
            if (old is { ValueKind: JsonValueKind.Array } list)
            {
                foreach (var warning in list.EnumerateArray()) warning.WriteTo(_writer);
            }
            _writer.WriteEndArray();
        };

        var changes = new Changes
        {
            ["nodes"] = n => Map(n, node => Object(node, _node)),
            ["geometry"] = g => Map(g, shape => Object(shape, _shape, keepOthers: name => ShapeFields.Contains(name)),
                keep: _ => level == GeometryLevel.Summary),
            ["scope"] = s =>
            {
                if (s.ValueKind == JsonValueKind.Null) newScope();
                else Object(s, scope, missing: new SortedDictionary<string, Action>(StringComparer.Ordinal) { ["geometry"] = writeLevel });
            },
            ["warnings"] = w => allWarnings(w)
        };
        if (types is not null) changes["types"] = t => Types(t, types);

        Object(root, changes, missing: new SortedDictionary<string, Action>(StringComparer.Ordinal)
        {
            ["scope"] = newScope,
            ["warnings"] = () => allWarnings(null)
        });
    }

    private void Types(JsonElement table, Dictionary<string, TypeDef> needed)
    {
        // Map gives no key, and the names that stay differ from type to type.
        _writer.WriteStartObject();
        foreach (var type in table.EnumerateObject())
        {
            if (!needed.TryGetValue(type.Name, out var definition)) continue;
            _writer.WritePropertyName(type.Name);
            Object(type.Value, new Changes
            {
                ["values"] = v => Map(v, number => number.WriteTo(_writer), keep: name => definition.Values?.ContainsKey(name) == true)
            });
        }
        _writer.WriteEndObject();
    }

    private void Value(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || Text(value, "kind") != ValueKinds.Geometry)
        {
            Object(value, _value);
            return;
        }

        Object(value, _leftOut, missing: new SortedDictionary<string, Action>(StringComparer.Ordinal)
        {
            ["reason"] = () => _writer.WriteStringValue(ValueReasons.GeometryLeftOut)
        });
    }

    /// <summary>In the order they are written in, which the materials that go were a part of.</summary>
    private void PlacedShapes(JsonElement shapes)
    {
        if (shapes.ValueKind != JsonValueKind.Array)
        {
            shapes.WriteTo(_writer);
            return;
        }

        var placed = new Dictionary<PlacedShape, JsonElement>();
        foreach (var shape in shapes.EnumerateArray())
        {
            var materials = Find(shape, "faceMaterials") is { ValueKind: JsonValueKind.Array } list && !IsForEachFace(list)
                ? list.EnumerateArray().Select(m => m.GetString()).ToList()
                : null;
            placed.Add(new PlacedShape { Shape = Text(shape, "shape"), PlacementHash = Text(shape, "placementHash"), FaceMaterials = materials }, shape);
        }

        _writer.WriteStartArray();
        foreach (var shape in GeometryHasher.Order(placed.Keys)) Object(placed[shape], _placed);
        _writer.WriteEndArray();
    }

    /// <summary>One entry stands for every face and stays. More are one for each face, and the faces are not there.</summary>
    private static bool IsForEachFace(JsonElement materials) =>
        materials.ValueKind == JsonValueKind.Array && materials.GetArrayLength() > 1;

    private void Empty()
    {
        _writer.WriteStartArray();
        _writer.WriteEndArray();
    }

    /// <param name="source">Copied as it is when it is not an object.</param>
    /// <param name="changes">For the properties that do not stay as they are.</param>
    /// <param name="missing">What to add unless it is written, each before the first name that sorts after it.</param>
    /// <param name="keepOthers">Which properties without a change stay. Null is all.</param>
    private void Object(JsonElement source, Changes changes, SortedDictionary<string, Action>? missing = null, Func<string, bool>? keepOthers = null)
    {
        if (source.ValueKind != JsonValueKind.Object)
        {
            source.WriteTo(_writer);
            return;
        }

        var properties = source.EnumerateObject()
            .Where(p => changes.TryGetValue(p.Name, out var change) ? change is not null : keepOthers?.Invoke(p.Name) != false)
            .ToList();
        var toAdd = missing?.Where(m => !properties.Any(p => string.Equals(p.Name, m.Key, StringComparison.OrdinalIgnoreCase))).ToList();

        _writer.WriteStartObject();
        foreach (var property in properties)
        {
            while (toAdd?.Count > 0 && string.CompareOrdinal(toAdd[0].Key, property.Name) < 0) AddFirst();

            _writer.WritePropertyName(property.Name);
            if (changes.TryGetValue(property.Name, out var change)) change!(property.Value);
            else property.Value.WriteTo(_writer);
        }
        while (toAdd?.Count > 0) AddFirst();
        _writer.WriteEndObject();

        void AddFirst()
        {
            _writer.WritePropertyName(toAdd![0].Key);
            toAdd[0].Value();
            toAdd.RemoveAt(0);
        }
    }

    private void Map(JsonElement map, Action<JsonElement> write, Func<string, bool>? keep = null)
    {
        if (map.ValueKind != JsonValueKind.Object)
        {
            map.WriteTo(_writer);
            return;
        }

        _writer.WriteStartObject();
        foreach (var entry in map.EnumerateObject())
        {
            if (keep?.Invoke(entry.Name) == false) continue;
            _writer.WritePropertyName(entry.Name);
            write(entry.Value);
        }
        _writer.WriteEndObject();
    }

    private void List(JsonElement list, Action<JsonElement> write)
    {
        if (list.ValueKind != JsonValueKind.Array)
        {
            list.WriteTo(_writer);
            return;
        }

        _writer.WriteStartArray();
        foreach (var item in list.EnumerateArray()) write(item);
        _writer.WriteEndArray();
    }

    /// <summary>Names of unknown fields of the shapes, and of the placements when those go too.</summary>
    private static SortedSet<string> LostFields(JsonElement root, GeometryLevel level)
    {
        var lost = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var shape in Entries(Find(root, "geometry"))) AddUnknown(shape, ShapeFields);
        if (level == GeometryLevel.Summary) return lost;

        foreach (var node in Entries(Find(root, "nodes")))
        {
            if (Find(node, "geometry") is not { } geometry) continue;
            AddUnknown(geometry, NodeGeometryFields);
            if (Find(geometry, "shapes") is not { ValueKind: JsonValueKind.Array } shapes) continue;
            foreach (var placed in shapes.EnumerateArray()) AddUnknown(placed, PlacementFields);
        }
        return lost;

        void AddUnknown(JsonElement item, HashSet<string> known)
        {
            if (item.ValueKind != JsonValueKind.Object) return;
            foreach (var property in item.EnumerateObject())
            {
                if (!known.Contains(property.Name)) lost.Add(property.Name);
            }
        }
    }

    private static IEnumerable<JsonElement> Entries(JsonElement? map) =>
        map is { ValueKind: JsonValueKind.Object } entries ? entries.EnumerateObject().Select(e => e.Value) : Enumerable.Empty<JsonElement>();

    private static HashSet<string> FieldsOf(Type type) =>
        new(type.GetProperties().Select(p => p.Name), StringComparer.OrdinalIgnoreCase);

    private static string? Text(JsonElement item, string name) =>
        Find(item, name) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static JsonElement? Find(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        if (item.TryGetProperty(name, out var exact)) return exact;
        foreach (var property in item.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        }
        return null;
    }
}
