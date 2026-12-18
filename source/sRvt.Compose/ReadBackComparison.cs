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
/// be numbered otherwise in the target, and are then reported although nothing changed.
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

    private sealed class Comparison(string? capturedName, string? name)
    {
        public List<ValueDifference> Differences { get; } = new();

        public void Text(string path, string? expected, string? actual)
        {
            if (!string.Equals(expected, actual, StringComparison.Ordinal))
                Differences.Add(new ValueDifference(path, expected, actual));
        }

        public void Value(string path, ValueNode? expected, ValueNode? actual)
        {
            if (!IsCaptured(expected)) return;

            if (actual is null || expected!.Kind != actual.Kind || expected.TypeName != actual.TypeName)
            {
                Differences.Add(new ValueDifference(path, Show(expected), Show(actual)));
                return;
            }

            switch (expected.Kind)
            {
                case ValueKinds.Object:
                    foreach (var member in (expected.Members ?? new()).OrderBy(m => m.Key, StringComparer.Ordinal))
                        Value($"{path}.members['{member.Key}']", member.Value, Find(actual.Members, member.Key));
                    break;

                case ValueKinds.Map:
                    var keys = (expected.Entries ?? new()).Keys.Union((actual.Entries ?? new()).Keys, StringComparer.Ordinal);
                    foreach (var key in keys.OrderBy(k => k, StringComparer.Ordinal))
                        Item($"{path}.entries['{key}']", Find(expected.Entries, key), Find(actual.Entries, key));
                    break;

                case ValueKinds.List when expected.Ordered == false:
                    Unordered(path, expected.Items ?? new(), actual.Items ?? new());
                    break;

                case ValueKinds.List:
                    var items = expected.Items ?? new();
                    var others = actual.Items ?? new();
                    for (var i = 0; i < Math.Max(items.Count, others.Count); i++)
                    {
                        Item($"{path}.items[{i.ToString(CultureInfo.InvariantCulture)}]",
                            i < items.Count ? items[i] : null, i < others.Count ? others[i] : null);
                    }

                    break;

                default:
                    if (!Same(expected, actual))
                        Differences.Add(new ValueDifference(path, Show(expected), Show(actual)));
                    break;
            }
        }

        /// <summary>Unlike an extra member, an extra item is a difference: the collection has grown.</summary>
        private void Item(string path, ValueNode? expected, ValueNode? actual)
        {
            if (expected is null)
                Differences.Add(new ValueDifference(path, null, Show(actual)));
            else
                Value(path, expected, actual);
        }

        private void Unordered(string path, List<ValueNode> expected, List<ValueNode> actual)
        {
            // An item that could not be written may still account for one that is there.
            var unknown = expected.Count(e => !IsCaptured(e));
            var extra = actual.Select(Show).ToList();
            foreach (var item in expected.Where(IsCaptured).Select(Show))
            {
                if (!extra.Remove(item))
                    Differences.Add(new ValueDifference(path + ".items", item, null));
            }

            foreach (var item in extra.Skip(unknown))
                Differences.Add(new ValueDifference(path + ".items", null, item));
        }

        private bool Same(ValueNode a, ValueNode b) =>
            Nullable.Equals(a.AsDouble, b.AsDouble)
            && a.AsInteger == b.AsInteger
            && a.AsBool == b.AsBool
            && a.Ref == b.Ref
            && (a.AsString == b.AsString || (a.AsString == capturedName && b.AsString == name));
    }

    private static bool IsCaptured(ValueNode? value) =>
        value is not null && value.Kind is not (ValueKinds.Error or ValueKinds.Denied or ValueKinds.Truncated);

    private static string? Show(ValueNode? value) => value?.Kind switch
    {
        null => null,
        ValueKinds.Ref or ValueKinds.Geometry => value.Ref,
        ValueKinds.String or ValueKinds.Enum or ValueKinds.TypeId => value.AsString,
        ValueKinds.Double => value.AsDouble is { } number ? CanonicalJson.NumberText(number) : value.AsString,
        ValueKinds.Int => value.AsInteger?.ToString(CultureInfo.InvariantCulture),
        ValueKinds.Bool => value.AsBool == true ? "true" : "false",
        ValueKinds.Null => "null",
        _ => CanonicalJson.Serialize(value)
    };
}
