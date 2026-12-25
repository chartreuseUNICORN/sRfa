using System.Text.Json.Serialization;

namespace sRvt.Index;

/// <summary>Whether there is a value, and if not, why. The numbers are in the index file.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ValueState
{
    Value = 0,

    /// <summary>Read, and there is nothing in it: null, a text without characters, or a collection without items.</summary>
    Empty = 1,

    /// <summary>Removed from the capture by <c>srvt redact</c>. Whether there was anything is not known.</summary>
    Redacted = 2,

    /// <summary>Left out, cut short or failed when the capture was made; <see cref="IndexedValue.Reason"/> or the type says why.</summary>
    NotCaptured = 3
}

/// <summary>At most the number of items asked for, and whether there were more.</summary>
public sealed record IndexPage<T>(IReadOnlyList<T> Items, bool HasMore);

/// <param name="Key">The key in the capture, a <c>UniqueId</c> for an element.</param>
/// <param name="Class">Full name of the class.</param>
/// <param name="Category">A <c>BuiltInCategory</c> name. Null when there is none.</param>
/// <param name="Name">The text <c>redacted</c> may stand for a removed name.</param>
/// <param name="IsStub">
/// The node is there only because another refers to it. It has no values because it was not read, not because it has none.
/// </param>
/// <param name="HasGeometry">Whether geometry is recorded for it. If not, <see cref="CaptureIndex.Envelope"/> may say why.</param>
public sealed record IndexedNode(string Key, string? Class, string? Category, string? Name, bool IsStub, bool HasGeometry);

/// <summary>One value of a node.</summary>
/// <param name="Path">Where it is in the node, such as <c>Definition.Fields[2].Name</c>.</param>
/// <param name="Kind">One of <see cref="ValueKinds"/>.</param>
/// <param name="State">Whether there is a value.</param>
/// <param name="Type">The type of an object, an enum value or an error.</param>
/// <param name="Number">A <see cref="long"/> or a <see cref="double"/>; 0 or 1 for a bool.</param>
/// <param name="Text">A text, enum or type id; the target of a ref; the hash of a geometry; <c>true</c> or <c>false</c>; NaN and the infinities.</param>
/// <param name="Unit">
/// The unit of a number, where the object that holds it names one. Otherwise null: the capture does not record
/// it, and lengths, areas and the like are in Revit's internal units.
/// </param>
/// <param name="Count">The number of items of a collection, also of one that was cut short.</param>
/// <param name="Reason">Why a value is not there.</param>
public sealed record IndexedValue(
    string Path, string Kind, ValueState State, string? Type, object? Number, string? Text, string? Unit, long? Count, string? Reason);

/// <param name="Kind">One of <see cref="ParameterKinds"/>.</param>
/// <param name="Key">What identifies it within its kind.</param>
/// <param name="StorageType">Revit's <c>StorageType</c> name.</param>
/// <param name="Spec">The Revit spec id that says which quantity a double is. The number is in Revit's internal unit for it. Null: not recorded.</param>
/// <param name="Display">What Revit showed. It depends on language and project units, and is not the value.</param>
/// <param name="Value">The value.</param>
public sealed record IndexedParameter(string Kind, string Key, string? StorageType, string? Spec, string? Display, IndexedValue Value);

/// <param name="Source">The node that refers.</param>
/// <param name="Path">The member or parameter that does.</param>
/// <param name="Target">A node key, or a built-in name such as <c>BuiltInCategory.OST_Walls</c>.</param>
/// <param name="TargetNode">Null when the target is not a node of the capture.</param>
public sealed record IndexedRef(IndexedNode Source, string Path, string Target, IndexedNode? TargetNode);

/// <summary>A reference from one node of the capture to another. <see cref="CaptureIndex.Links"/> gives all of them.</summary>
/// <param name="Source">The key of the node that refers.</param>
/// <param name="Path">The member or parameter that does.</param>
/// <param name="Target">The key of the node it refers to.</param>
public readonly record struct IndexedLink(string Source, string Path, string Target);

/// <summary>The box around the shapes of a node, in model coordinates, in feet.</summary>
/// <param name="Key">The node.</param>
/// <param name="Min">The corner with the smallest coordinates.</param>
/// <param name="Max">The corner with the largest coordinates.</param>
public readonly record struct IndexedBox(string Key, (double X, double Y, double Z) Min, (double X, double Y, double Z) Max);

/// <param name="Shape">The key in the capture's <c>geometry</c>, where the shape itself is.</param>
/// <param name="PlacementHash">The hash of where it is.</param>
public sealed record IndexedShape(string Shape, string? PlacementHash);
