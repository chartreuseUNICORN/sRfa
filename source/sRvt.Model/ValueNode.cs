// Revit-FREE, like every file in this assembly (see FamilyModel.cs). Revit identities — ElementId,
// ForgeTypeId, UniqueId, BuiltInCategory — reach this type only as strings, put there by the
// project-capture adapter.
using System.Collections.Generic;

namespace sRvt;

/// <summary>
/// One captured value in a project capture: the output of the reflection walker in
/// <c>sRvt.Reflection</c> (docs/PROJECT-CAPTURE-PLAN.md, "Value encoding").
/// </summary>
/// <remarks>
/// <para>
/// <b>Flat, not polymorphic.</b> One type with a <see cref="Kind"/> string and nullable per-kind
/// slots, the same choice <see cref="ParameterValue"/> made:
/// a <c>$type</c> discriminator has to stay the first property, and the canonical serializer's
/// recursive ordinal key sort moves it. Only the slots of the node's kind are set; every other
/// slot is null and therefore omitted by <c>CanonicalJson</c>.
/// </para>
/// <para>
/// Slots per kind (see <see cref="ValueKinds"/>):
/// <c>double</c> — <see cref="AsDouble"/>, or <see cref="AsString"/> holding <c>NaN</c>,
/// <c>Infinity</c> or <c>-Infinity</c> (JSON has no literal for them);
/// <c>int</c> — <see cref="AsInteger"/>; <c>bool</c> — <see cref="AsBool"/>;
/// <c>string</c> / <c>typeId</c> — <see cref="AsString"/>;
/// <c>enum</c> — <see cref="AsString"/>, the member name, and <see cref="TypeName"/>; its number is in
/// <see cref="DocumentCapture.Types"/>;
/// <c>ref</c> — <see cref="Ref"/>; <c>object</c> — <see cref="TypeName"/> and
/// <see cref="Members"/>; <c>list</c> — <see cref="Items"/> and <see cref="Ordered"/>;
/// <c>map</c> — <see cref="Entries"/>; <c>error</c> — <see cref="TypeName"/>, the exception type
/// only, never its message (messages carry ids and locale text);
/// <c>denied</c> / <c>truncated</c> — <see cref="Reason"/>, and for a truncated collection
/// <see cref="Count"/>, the number of items it really had; <c>null</c> — nothing.
/// <c>geometry</c> — <see cref="Ref"/> holds the lowercase hex sha256 key of the envelope's
/// <see cref="DocumentCapture.Geometry"/> entry; the blob itself is never inlined, because it is
/// deduplicated across every element that shares it.
/// </para>
/// <para>
/// <b>Dictionaries, not sorted dictionaries.</b> Key order is imposed by <c>CanonicalJson</c> on
/// output (ordinal, recursive), so the in-memory order does not matter, and a
/// <c>SortedDictionary&lt;string, T&gt;</c> rebuilt by the deserializer would get the
/// culture-sensitive default comparer.
/// </para>
/// </remarks>
public sealed class ValueNode
{
    /// <summary>One of the <see cref="ValueKinds"/> constants.</summary>
    public string? Kind { get; set; }

    public double? AsDouble { get; set; }

    /// <summary>Every integral CLR type. <c>long</c>, because <c>ElementId.Value</c> is 64-bit from R24.</summary>
    public long? AsInteger { get; set; }

    public bool? AsBool { get; set; }

    public string? AsString { get; set; }

    /// <summary>
    /// For <c>ref</c>: a target node key (a <c>UniqueId</c>) or a built-in name in the
    /// <see cref="BuiltInRefs"/> form. For <c>geometry</c>: the sha256 key of a
    /// <see cref="DocumentCapture.Geometry"/> entry.
    /// </summary>
    public string? Ref { get; set; }

    /// <summary>
    /// Runtime type name of an <c>object</c>, enum type name of an <c>enum</c>, or exception type name
    /// of an <c>error</c>. Files written before enums had one lack it, so its absence there is valid.
    /// </summary>
    public string? TypeName { get; set; }

    public Dictionary<string, ValueNode>? Members { get; set; }

    public List<ValueNode>? Items { get; set; }

    /// <summary>
    /// <c>true</c> when the list's order is meaningful (API order kept); <c>false</c> when the
    /// items were sorted by their canonical text because the source collection is unordered.
    /// </summary>
    public bool? Ordered { get; set; }

    public Dictionary<string, ValueNode>? Entries { get; set; }

    public string? Reason { get; set; }

    public int? Count { get; set; }

    public static ValueNode Null() => new() { Kind = ValueKinds.Null };

    public static ValueNode FromDouble(double value)
    {
        // Spelled out rather than formatted: the infinity symbol is culture data, and runtimes
        // have disagreed about it.
        if (double.IsNaN(value))
            return new ValueNode { Kind = ValueKinds.Double, AsString = "NaN" };
        if (double.IsPositiveInfinity(value))
            return new ValueNode { Kind = ValueKinds.Double, AsString = "Infinity" };
        if (double.IsNegativeInfinity(value))
            return new ValueNode { Kind = ValueKinds.Double, AsString = "-Infinity" };

        // -0.0 becomes 0.0: the canonical G17 text of -0.0 is "0" on net48 and "-0" on net8,
        // so keeping the sign would make the same capture differ between Revit 2024 and 2025.
        if (value == 0)
            value = 0.0;

        return new ValueNode { Kind = ValueKinds.Double, AsDouble = value };
    }

    public static ValueNode FromInteger(long value) => new() { Kind = ValueKinds.Int, AsInteger = value };

    public static ValueNode FromBool(bool value) => new() { Kind = ValueKinds.Bool, AsBool = value };

    public static ValueNode FromString(string value) => new() { Kind = ValueKinds.String, AsString = value };

    public static ValueNode FromEnum(string typeName, string memberName) =>
        new() { Kind = ValueKinds.Enum, TypeName = typeName, AsString = memberName };

    public static ValueNode FromTypeId(string typeId) => new() { Kind = ValueKinds.TypeId, AsString = typeId };

    public static ValueNode FromRef(string target) => new() { Kind = ValueKinds.Ref, Ref = target };

    public static ValueNode FromGeometry(string sha256) => new() { Kind = ValueKinds.Geometry, Ref = sha256 };

    public static ValueNode FromObject(string typeName, Dictionary<string, ValueNode> members) =>
        new() { Kind = ValueKinds.Object, TypeName = typeName, Members = members };

    public static ValueNode FromList(List<ValueNode> items, bool ordered) =>
        new() { Kind = ValueKinds.List, Items = items, Ordered = ordered };

    public static ValueNode FromMap(Dictionary<string, ValueNode> entries) => new() { Kind = ValueKinds.Map, Entries = entries };

    public static ValueNode Error(string exceptionTypeName) => new() { Kind = ValueKinds.Error, TypeName = exceptionTypeName };

    public static ValueNode Denied(string reason) => new() { Kind = ValueKinds.Denied, Reason = reason };

    public static ValueNode Truncated(string reason, int? count = null) =>
        new() { Kind = ValueKinds.Truncated, Reason = reason, Count = count };
}

/// <summary>The <see cref="ValueNode.Kind"/> strings. These are the wire format: never rename one.</summary>
public static class ValueKinds
{
    public const string Double = "double";
    public const string Int = "int";
    public const string Bool = "bool";
    public const string String = "string";
    public const string Enum = "enum";
    public const string TypeId = "typeId";
    public const string Ref = "ref";
    public const string Object = "object";
    public const string List = "list";
    public const string Map = "map";
    public const string Geometry = "geometry";
    public const string Error = "error";
    public const string Denied = "denied";
    public const string Truncated = "truncated";

    /// <summary>
    /// A member or item whose value is <c>null</c>. Not in the plan's table, which has no way to
    /// say "read, and null"; omitting the member instead would make an ordered list's positions
    /// shift.
    /// </summary>
    public const string Null = "null";
}

/// <summary>Standard <see cref="ValueNode.Reason"/> strings the walker writes.</summary>
public static class ValueReasons
{
    /// <summary>The value is an object already on the current walk path.</summary>
    public const string Cycle = "cycle";

    /// <summary>A descriptor disabled the member.</summary>
    public const string Disabled = "disabled";

    /// <summary>A descriptor deferred the member; the walker never evaluates deferred members.</summary>
    public const string Deferred = "deferred";

    /// <summary>The member is on the determinism deny-list: its value changes without a model edit.</summary>
    public const string Determinism = "determinism";

    /// <summary>The value has no deterministic encoding (a delegate, a pointer), or is not of the model (an object of .NET itself).</summary>
    public const string Unsupported = "unsupported";

    /// <summary>The walk reached the depth budget; the value was not expanded.</summary>
    public const string MaxDepth = "max-depth";

    /// <summary>The collection had more items than the size budget; see <see cref="ValueNode.Count"/>.</summary>
    public const string MaxCollectionSize = "max-collection-size";

    /// <summary>The value named a shape, and <see cref="GeometryReduction"/> left the shapes out.</summary>
    public const string GeometryLeftOut = "geometry-left-out";

    /// <summary>Revit had not brought the value up to date, and a capture does not make it do so.</summary>
    public const string OutOfDate = "out-of-date";
}
