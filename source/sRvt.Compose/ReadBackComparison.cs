using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Compose;

/// <summary>
/// Checks one composed object against what was to be written. Not a comparison of captures: it looks
/// only at captured values, so whatever else the target object has is not a difference. One exception
/// is <see cref="LeftOver"/>.
/// </summary>
/// <remarks>
/// Numbers must be equal to the last bit. Map entries that the capture numbered (<c>key#2</c>) may
/// be numbered otherwise in the target, and are then reported although nothing changed. An older
/// capture has no type names for enum values, so a missing one is not a difference. Nor is another
/// version of a unit or spec id (<see cref="TypeIds"/>), as a value or as the key of a map.
/// </remarks>
public static class ReadBackComparison
{
    /// <param name="expected">From <see cref="NodeRefs.Portable"/>.</param>
    /// <param name="capturedName">
    /// The name before a copy was renamed. A parameter may hold it too, and reads back as the new one.
    /// </param>
    internal static List<ValueDifference> Compare(Node expected, Node actual, string? capturedName)
    {
        var found = new Comparison(capturedName, expected.Name);
        found.Text("class", expected.Class, actual.Class);
        found.Text("category", expected.Category, actual.Category);
        found.Text("name", expected.Name, actual.Name);

        foreach (var member in expected.Members.OrderBy(m => m.Key, StringComparer.Ordinal))
            found.Value($"members['{member.Key}']", member.Value, Find(actual.Members, member.Key));

        foreach (var parameter in expected.Parameters.Where(p => p is not null))
        {
            var read = actual.Parameters?.FirstOrDefault(p => p?.Kind == parameter.Kind && p?.Key == parameter.Key);
            // The target does not bind it, and it was not filled in, so nothing was lost.
            if (read is null && parameter.Kind is ParameterKinds.Shared or ParameterKinds.Project && !HasValue(parameter)) continue;

            found.Value($"parameters['{parameter.Kind}:{parameter.Key}']", parameter.Value, read?.Value);
        }

        if (expected.Geometry is not null)
        {
            found.Text("geometry", CanonicalJson.Serialize(expected.Geometry),
                actual.Geometry is null ? null : CanonicalJson.Serialize(actual.Geometry));
        }

        return found.Differences;
    }

    /// <summary>The values that a duplicated object kept from the one it was made from, and that the source does not have.</summary>
    /// <remarks>
    /// Only parameters that a document binds, shared or not. Those are the document's own, so one that
    /// the source lacks is foreign to it. A member or a built-in parameter comes with the class: if the
    /// source lacks one, it was not recorded or belongs to another Revit version. A parameter without a
    /// value is not reported. An unset number reads as 0, and then has no display text.
    /// </remarks>
    internal static IEnumerable<ValueDifference> LeftOver(Node expected, Node actual) =>
        (actual.Parameters ?? new()).Where(p => p is { Kind: ParameterKinds.Shared or ParameterKinds.Project } && HasValue(p)
                && expected.Parameters?.Any(e => e?.Kind == p.Kind && e?.Key == p.Key) != true)
            .Select(p => new ValueDifference($"parameters['{p.Kind}:{p.Key}']", null, Show(p.Value)));

    private static bool HasValue(ParameterEntry parameter) =>
        IsCaptured(parameter.Value) && parameter.Value!.Kind != ValueKinds.Null && parameter.Value.AsString != ""
        && (parameter.Display is not null || (parameter.Value.AsInteger != 0 && parameter.Value.AsDouble != 0));

    /// <summary>Whether one value reads back as recorded, for an executor that sets only what does not.</summary>
    public static bool Same(ValueNode expected, ValueNode? actual)
    {
        var found = new Comparison(null, null, probe: true);
        found.Value("", expected, actual);
        return !found.Differs;
    }

    private static ValueNode? Find(Dictionary<string, ValueNode>? values, string key) =>
        values is not null && values.TryGetValue(key, out var value) ? value : null;

    /// <param name="probe">Only find out whether there is a difference, without describing it.</param>
    private sealed class Comparison(string? capturedName, string? name, bool probe = false)
    {
        public List<ValueDifference> Differences { get; } = new();

        /// <summary>Set by a probe, which then stops.</summary>
        public bool Differs { get; private set; }

        public void Text(string path, string? expected, string? actual)
        {
            if (!string.Equals(expected, actual, StringComparison.Ordinal))
                Differences.Add(new ValueDifference(path, expected, actual));
        }

        public void Value(string path, ValueNode? expected, ValueNode? actual)
        {
            if (Differs || !IsCaptured(expected)) return;

            if (actual is null || expected!.Kind != actual.Kind || !SameType(expected, actual))
            {
                Add(path, expected, actual);
                return;
            }

            switch (expected.Kind)
            {
                case ValueKinds.Object:
                    // Only a description needs an order, and a probe is made for every pair of items.
                    IEnumerable<KeyValuePair<string, ValueNode>> members = expected.Members ?? new();
                    foreach (var member in probe ? members : members.OrderBy(m => m.Key, StringComparer.Ordinal))
                        Value(At(path, "members", member.Key), member.Value, Find(actual.Members, member.Key));
                    break;

                case ValueKinds.Map:
                    var written = expected.Entries ?? new();
                    var read = actual.Entries ?? new();
                    var pairs = TypeIds.Pair(written.Keys, read.Keys);
                    var paired = new HashSet<string>(pairs.Values, StringComparer.Ordinal);
                    foreach (var key in written.Keys.Concat(read.Keys.Where(k => !paired.Contains(k))).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
                        Item(At(path, "entries", key), Find(written, key), Find(read, pairs.TryGetValue(key, out var other) ? other : key));
                    break;

                case ValueKinds.List when expected.Ordered == false:
                    Unordered(path, expected.Items ?? new(), actual.Items ?? new());
                    break;

                case ValueKinds.List:
                    var items = expected.Items ?? new();
                    var others = actual.Items ?? new();
                    for (var i = 0; i < Math.Max(items.Count, others.Count); i++)
                    {
                        Item(probe ? path : $"{path}.items[{i.ToString(CultureInfo.InvariantCulture)}]",
                            i < items.Count ? items[i] : null, i < others.Count ? others[i] : null);
                    }

                    break;

                default:
                    if (!Same(expected, actual))
                        Add(path, expected, actual);
                    break;
            }
        }

        /// <summary>Unlike an extra member, an extra item is a difference: the collection has grown.</summary>
        private void Item(string path, ValueNode? expected, ValueNode? actual)
        {
            if (expected is null)
                Add(path, null, actual);
            else
                Value(path, expected, actual);
        }

        private void Unordered(string path, List<ValueNode> expected, List<ValueNode> actual)
        {
            var written = expected.Where(IsCaptured).ToList();
            var missing = Unmatched(written, actual, CanonicalJson.Serialize, (_, _) => true, out var extra);

            // Equal items are paired first. Pairing by rule compares every item with every other, and
            // each takes the first that fits, so an item that was not captured in full may take
            // another's match. That can report a difference too many, but never hides one.
            missing = Unmatched(missing, extra, i => CanonicalJson.Serialize(Untyped(i)), Fits, out extra);
            missing = Unmatched(missing, extra, Kin, Fits, out extra);
            foreach (var item in missing)
                Add(path + ".items", item, null);

            // An item that could not be written may still account for one that is there.
            foreach (var item in extra.Skip(expected.Count - written.Count))
                Add(path + ".items", null, item);
        }

        /// <summary>
        /// What two items must share to be compared by rule: their values when only an equal one can
        /// fit, and otherwise no more than their kind.
        /// </summary>
        private string Kin(ValueNode item) => item.Kind switch
        {
            ValueKinds.Object or ValueKinds.List or ValueKinds.Map => item.Kind,
            ValueKinds.String when item.AsString == capturedName || item.AsString == name => item.Kind,
            _ => CanonicalJson.Serialize(Untyped(item))
        };

        private bool Fits(ValueNode expected, ValueNode actual)
        {
            var found = new Comparison(capturedName, name, probe: true);
            found.Value("", expected, actual);
            return !found.Differs;
        }

        private void Add(string path, ValueNode? expected, ValueNode? actual)
        {
            if (probe)
                Differs = true;
            else
                Differences.Add(new ValueDifference(path, Show(expected), Show(actual)));
        }

        private string At(string path, string part, string key) => probe ? path : $"{path}.{part}['{key}']";

        private bool Same(ValueNode a, ValueNode b) =>
            Nullable.Equals(a.AsDouble, b.AsDouble)
            && a.AsInteger == b.AsInteger
            && a.AsBool == b.AsBool
            && a.Ref == b.Ref
            && (a.AsString == b.AsString || (a.Kind == ValueKinds.TypeId && TypeIds.Same(a.AsString, b.AsString)) || (a.AsString == capturedName && b.AsString == name));
    }

    private static bool SameType(ValueNode a, ValueNode b) =>
        a.TypeName == b.TypeName || (a.Kind == ValueKinds.Enum && (a.TypeName is null || b.TypeName is null));

    /// <summary>Pairs each expected item with one actual item that has the same text and fits.</summary>
    /// <returns>The expected items left over, in order.</returns>
    private static List<ValueNode> Unmatched(
        List<ValueNode> expected, List<ValueNode> actual, Func<ValueNode, string> text, Func<ValueNode, ValueNode, bool> fits,
        out List<ValueNode> extra)
    {
        var free = actual.Select((item, index) => (item, index)).GroupBy(a => text(a.item), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var missing = new List<ValueNode>();
        foreach (var item in expected)
        {
            var match = free.TryGetValue(text(item), out var candidates) ? candidates.FindIndex(c => fits(item, c.item)) : -1;
            if (match < 0)
                missing.Add(item);
            else
                candidates!.RemoveAt(match);
        }

        extra = free.Values.SelectMany(c => c).OrderBy(c => c.index).Select(c => c.item).ToList();
        return missing;
    }

    /// <summary>A copy without the type names of enum values and the versions of ids, which also decide the order of an unordered list.</summary>
    private static ValueNode Untyped(ValueNode value)
    {
        if (value.Kind == ValueKinds.Enum) return new ValueNode { Kind = value.Kind, AsString = value.AsString };
        if (value.Kind == ValueKinds.TypeId && value.AsString is { } id) return ValueNode.FromTypeId(TypeIds.WithoutVersion(id));
        if (value.Members is null && value.Items is null && value.Entries is null) return value;

        var items = value.Items?.Select(Untyped);
        if (value.Ordered == false)
            items = items?.OrderBy(CanonicalJson.Serialize, StringComparer.Ordinal);
        return new ValueNode
        {
            Kind = value.Kind,
            TypeName = value.TypeName,
            Ordered = value.Ordered,
            Members = value.Members?.ToDictionary(m => m.Key, m => Untyped(m.Value)),
            Items = items?.ToList(),
            Entries = value.Entries?.ToDictionary(e => e.Key, e => Untyped(e.Value))
        };
    }

    private static bool IsCaptured(ValueNode? value) =>
        value is not null && value.Kind is not (ValueKinds.Error or ValueKinds.Denied or ValueKinds.Truncated);

    private static string? Show(ValueNode? value) => value?.Kind switch
    {
        null => null,
        ValueKinds.Ref or ValueKinds.Geometry => value.Ref,
        ValueKinds.Enum when value.TypeName is not null => value.TypeName + "." + value.AsString,
        ValueKinds.String or ValueKinds.Enum or ValueKinds.TypeId => value.AsString,
        ValueKinds.Double => value.AsDouble is { } number ? CanonicalJson.NumberText(number) : value.AsString,
        ValueKinds.Int => value.AsInteger?.ToString(CultureInfo.InvariantCulture),
        ValueKinds.Bool => value.AsBool == true ? "true" : "false",
        ValueKinds.Null => "null",
        _ => CanonicalJson.Serialize(value)
    };
}
