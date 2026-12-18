using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Compose;

/// <summary>
/// Checks one composed object against what was to be written. Not a comparison of captures: it looks
/// only at captured values, so whatever else the target object has is not a difference.
/// </summary>
/// <remarks>
/// Numbers must be equal to the last bit. Map entries that the capture numbered (<c>key#2</c>) may
/// be numbered otherwise in the target, and are then reported although nothing changed. An older
/// capture has no type names for enum values, so a missing one is not a difference.
/// </remarks>
internal static class ReadBackComparison
{
    /// <param name="expected">From <see cref="NodeRefs.Portable"/>.</param>
    /// <param name="capturedName">
    /// The name before a copy was renamed. A parameter may hold it too, and reads back as the new one.
    /// </param>
    public static List<ValueDifference> Compare(Node expected, Node actual, string? capturedName)
    {
        var found = new Comparison(capturedName, expected.Name);
        found.Text("class", expected.Class, actual.Class);
        found.Text("category", expected.Category, actual.Category);
        found.Text("name", expected.Name, actual.Name);

        foreach (var member in expected.Members.OrderBy(m => m.Key, StringComparer.Ordinal))
            found.Value($"members['{member.Key}']", member.Value, Find(actual.Members, member.Key));

        foreach (var parameter in expected.Parameters.Where(p => p is not null))
        {
            found.Value($"parameters['{parameter.Kind}:{parameter.Key}']", parameter.Value,
                actual.Parameters?.FirstOrDefault(p => p?.Kind == parameter.Kind && p?.Key == parameter.Key)?.Value);
        }

        if (expected.Geometry is not null)
        {
            found.Text("geometry", CanonicalJson.Serialize(expected.Geometry),
                actual.Geometry is null ? null : CanonicalJson.Serialize(actual.Geometry));
        }

        return found.Differences;
    }

    private static ValueNode? Find(Dictionary<string, ValueNode>? values, string key) =>
        values is not null && values.TryGetValue(key, out var value) ? value : null;

    /// <param name="probe">Only find out whether there is a difference, without describing it.</param>
    private sealed class Comparison(string? capturedName, string? name, bool probe = false)
    {
        public List<ValueDifference> Differences { get; } = new();

        /// <summary>Set by a probe, which then stops.</summary>
        private bool Differs { get; set; }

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
                    foreach (var member in (expected.Members ?? new()).OrderBy(m => m.Key, StringComparer.Ordinal))
                        Value(At(path, "members", member.Key), member.Value, Find(actual.Members, member.Key));
                    break;

                case ValueKinds.Map:
                    var keys = (expected.Entries ?? new()).Keys.Union((actual.Entries ?? new()).Keys, StringComparer.Ordinal);
                    foreach (var key in keys.OrderBy(k => k, StringComparer.Ordinal))
                        Item(At(path, "entries", key), Find(expected.Entries, key), Find(actual.Entries, key));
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

            // Equal items are paired first, so that a less certain one does not take another's match,
            // and because pairing by rule alone compares every item with every other.
            missing = Unmatched(missing, extra, i => CanonicalJson.Serialize(Untyped(i)), Fits, out extra);
            missing = Assigned(missing, extra, out extra);
            foreach (var item in missing)
                Add(path + ".items", item, null);

            // An item that could not be written may still account for one that is there.
            foreach (var item in extra.Skip(expected.Count - written.Count))
                Add(path + ".items", null, item);
        }

        /// <summary>
        /// Pairs as many items as the rules allow. One item may fit several others, so a pair is
        /// changed again when that lets another item find its match.
        /// </summary>
        /// <returns>The expected items left over, in order.</returns>
        private List<ValueNode> Assigned(List<ValueNode> expected, List<ValueNode> actual, out List<ValueNode> extra)
        {
            var pairOf = Enumerable.Repeat(-1, expected.Count).ToArray();
            var takenBy = Enumerable.Repeat(-1, actual.Count).ToArray();
            var next = 0;
            for (var start = 0; start < expected.Count; start++)
            {
                if (!CanFitAnother(expected[start])) continue;

                var reachedFrom = new Dictionary<int, int>();
                var unread = new Queue<int>();
                unread.Enqueue(start);
                while (unread.Count > 0 && pairOf[start] < 0)
                {
                    var item = unread.Dequeue();

                    // Both lists usually have the same order, so the match tends to follow the last one.
                    for (var step = 0; step < actual.Count; step++)
                    {
                        var other = (next + step) % actual.Count;
                        if (reachedFrom.ContainsKey(other) || !Fits(expected[item], actual[other])) continue;

                        reachedFrom[other] = item;
                        if (takenBy[other] >= 0)
                        {
                            unread.Enqueue(takenBy[other]);
                            continue;
                        }

                        next = other + 1;
                        for (var free = other; free >= 0;)
                        {
                            var owner = reachedFrom[free];
                            var before = pairOf[owner];
                            (pairOf[owner], takenBy[free]) = (free, owner);
                            free = owner == start ? -1 : before;
                        }

                        break;
                    }
                }
            }

            extra = actual.Where((_, i) => takenBy[i] < 0).ToList();
            return expected.Where((_, i) => pairOf[i] < 0).ToList();
        }

        /// <summary>Whether an item can fit one that is not equal to it, apart from the type names of enums.</summary>
        private bool CanFitAnother(ValueNode item) =>
            item.Kind is ValueKinds.Object or ValueKinds.List or ValueKinds.Map
            || (item.Kind == ValueKinds.String && item.AsString == capturedName);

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
            && (a.AsString == b.AsString || (a.AsString == capturedName && b.AsString == name));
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

    /// <summary>A copy without the type names of enum values, which also decide the order of an unordered list.</summary>
    private static ValueNode Untyped(ValueNode value)
    {
        if (value.Kind == ValueKinds.Enum) return new ValueNode { Kind = value.Kind, AsString = value.AsString };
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
