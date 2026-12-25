namespace sRvt.Explorer.Shapes;

/// <summary>Something in a capture that the preview cannot draw. The message is for the user and names no data of the model.</summary>
internal sealed class NotDrawnException(string message) : Exception(message);

/// <summary>Reads the members of a recorded curve or surface.</summary>
internal readonly struct Recorded(string? type, IReadOnlyDictionary<string, ValueNode>? members)
{
    private const string Db = "Autodesk.Revit.DB.";

    /// <summary>The type name without Revit's namespace.</summary>
    public string Type { get; } = type is null ? "unknown" : type.StartsWith(Db, StringComparison.Ordinal) ? type[Db.Length..] : type;

    public static Recorded Of(PrimitiveDef primitive) => new(primitive.Type, primitive.Members);

    public ValueNode? this[string name] => members?.GetValueOrDefault(name);

    /// <summary>An object in a member. Null when there is none.</summary>
    public Recorded? Child(string name) =>
        this[name] is { Kind: ValueKinds.Object, Members: { } inner } node ? new Recorded(node.TypeName, inner) : null;

    public double? Number(string name) => Number(this[name]);

    public bool? Flag(string name) => this[name]?.AsBool;

    public Vec? Point(string name) => Point(this[name]);

    public Vec NeedPoint(string name) => Point(name) ?? throw Missing(name);

    public double NeedNumber(string name) => Number(name) ?? throw Missing(name);

    /// <summary>The two values of a member that takes 0 or 1, such as <c>GetEndPoint</c>.</summary>
    public (Vec Start, Vec End)? Ends(string name) =>
        this[name]?.Entries is { } entries && Point(entries.GetValueOrDefault("0")) is { } start && Point(entries.GetValueOrDefault("1")) is { } end
            ? (start, end) : null;

    public (double Start, double End)? NumberEnds(string name) =>
        this[name]?.Entries is { } entries && Number(entries.GetValueOrDefault("0")) is { } start && Number(entries.GetValueOrDefault("1")) is { } end
            ? (start, end) : null;

    /// <summary>Null when the list is not there or an item is not a point.</summary>
    public Vec[]? Points(string name) => All(name, Point);

    public double[]? Numbers(string name) => All(name, Number);

    public NotDrawnException Missing(string name) => new($"The capture has no {name} for a {Type}.");

    private T[]? All<T>(string name, Func<ValueNode?, T?> read) where T : struct
    {
        if (this[name]?.Items is not { Count: > 0 } items) return null;
        var values = items.Select(read).ToArray();
        return values.All(v => v is not null) ? values.Select(v => v!.Value).ToArray() : null;
    }

    private static double? Number(ValueNode? node) => (node?.AsDouble ?? node?.AsInteger) is { } value && double.IsFinite(value) ? value : null;

    private static Vec? Point(ValueNode? node) =>
        node?.Members is { } m && Number(m.GetValueOrDefault("X")) is { } x && Number(m.GetValueOrDefault("Y")) is { } y && Number(m.GetValueOrDefault("Z")) is { } z
            ? new Vec(x, y, z) : null;
}
