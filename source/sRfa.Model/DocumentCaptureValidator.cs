using System;
using System.Collections.Generic;
using System.Text.Json;

namespace sRfa;

/// <summary>
/// Structural checks over a loaded <see cref="DocumentCapture"/>, reported as a list of
/// human-readable problems — the same shape the CLI's family validator returns, so
/// <c>srfa validate</c> prints both the same way.
/// </summary>
/// <remarks>
/// <para>
/// <b>What "valid" means here</b> (docs/PROJECT-CAPTURE-PLAN.md, "Schema"): the envelope declares
/// a kind and schema this library knows, every <c>ref</c> anywhere resolves to a node key or a
/// built-in (<see cref="BuiltInRefs"/>), every <c>geometry</c> value's hash resolves to a
/// <see cref="DocumentCapture.Geometry"/> entry, and no key is duplicated.
/// </para>
/// <para>
/// <b>Duplicate keys need the source text.</b> Once deserialized into a dictionary a repeated
/// JSON key is already gone — one value silently won. So the exact-duplicate check runs over the
/// raw JSON when it is supplied (<see cref="Validate(DocumentCapture, string)"/>); the
/// case-folding check (two node or geometry keys differing only by case) runs on the model.
/// </para>
/// <para>
/// Like the family validator, nothing here is a completeness requirement: an empty capture is
/// valid. Absent data means "not captured".
/// </para>
/// </remarks>
public static class DocumentCaptureValidator
{
    /// <summary>Validate the model alone. Exact duplicate JSON keys cannot be seen this way; see the overload.</summary>
    public static List<string> Validate(DocumentCapture capture) => Validate(capture, null);

    /// <summary>
    /// Validate the model and, when <paramref name="sourceJson"/> is given, the text it was read
    /// from for duplicate keys.
    /// </summary>
    public static List<string> Validate(DocumentCapture capture, string? sourceJson)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));

        var problems = new List<string>();

        if (capture.Kind != DocumentKinds.Project)
        {
            problems.Add(capture.Kind is null
                ? $"kind is missing, expected '{DocumentKinds.Project}'."
                : $"kind is '{capture.Kind}', which this library does not know; expected '{DocumentKinds.Project}'.");
        }

        if (capture.SchemaVersion != SchemaVersions.DocumentCaptureCurrent)
        {
            problems.Add(
                $"schemaVersion is {capture.SchemaVersion}, expected {SchemaVersions.DocumentCaptureCurrent}.");
        }

        if (capture.CapturedUtc.HasValue && capture.CapturedUtc.Value.Kind != DateTimeKind.Utc)
        {
            problems.Add(
                $"capturedUtc has Kind={capture.CapturedUtc.Value.Kind}, expected Utc. A local-kind "
                + "value serializes with an offset instead of 'Z'.");
        }

        if (sourceJson is not null)
            problems.AddRange(FindDuplicateKeys(sourceJson));

        var nodes = capture.Nodes ?? new Dictionary<string, Node>();
        var geometry = capture.Geometry ?? new Dictionary<string, GeometryBlob>();

        CheckKeys(nodes.Keys, "node", problems);
        CheckKeys(geometry.Keys, "geometry", problems);

        var context = new Context(nodes, geometry, problems);

        foreach (var pair in nodes)
        {
            var where = $"nodes['{pair.Key}']";
            var node = pair.Value;
            if (node is null)
            {
                problems.Add($"{where} is null.");
                continue;
            }

            if (node.Members is not null)
            {
                foreach (var member in node.Members)
                    CheckValue(member.Value, $"{where}.members['{member.Key}']", context);
            }

            if (node.Parameters is not null)
                CheckParameters(node.Parameters, where, context);
        }

        foreach (var pair in geometry)
        {
            var where = $"geometry['{pair.Key}']";
            if (pair.Value is null)
            {
                problems.Add($"{where} is null.");
                continue;
            }

            if (pair.Value.Brep is not null)
                CheckValue(pair.Value.Brep, $"{where}.brep", context);
        }

        return problems;
    }

    /// <summary>
    /// Every JSON object anywhere in <paramref name="json"/> that repeats a property name
    /// (ordinal, so case-sensitive), as one problem each.
    /// </summary>
    /// <exception cref="JsonException">The text is not JSON.</exception>
    public static List<string> FindDuplicateKeys(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        var problems = new List<string>();
        using var document = JsonDocument.Parse(json);
        FindDuplicateKeys(document.RootElement, "$", problems);
        return problems;
    }

    private static void FindDuplicateKeys(JsonElement element, string path, List<string> problems)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    if (!seen.Add(property.Name))
                        problems.Add($"duplicate key '{property.Name}' in {path}.");
                    FindDuplicateKeys(property.Value, $"{path}['{property.Name}']", problems);
                }
                break;

            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    FindDuplicateKeys(item, $"{path}[{index}]", problems);
                    index++;
                }
                break;
        }
    }

    /// <summary>
    /// Keys are matched ordinally, but two that differ only by case are rejected: the planned
    /// split layout writes one file per key, and Windows and macOS filesystems fold case.
    /// </summary>
    private static void CheckKeys(IEnumerable<string> keys, string what, List<string> problems)
    {
        var folded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
            if (string.IsNullOrEmpty(key))
            {
                problems.Add($"a {what} key is empty.");
                continue;
            }

            if (folded.TryGetValue(key, out var first))
                problems.Add($"{what} keys '{first}' and '{key}' differ only by case.");
            else
                folded[key] = key;
        }
    }

    private static void CheckParameters(List<ParameterEntry> parameters, string where, Context context)
    {
        var identities = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            var at = $"{where}.parameters[{i}]";
            if (parameter is null)
            {
                context.Problems.Add($"{at} is null.");
                continue;
            }

            if (!ParameterKinds.IsKnown(parameter.Kind))
            {
                context.Problems.Add(
                    $"{at} has kind '{parameter.Kind}'; expected '{ParameterKinds.BuiltIn}', "
                    + $"'{ParameterKinds.Shared}' or '{ParameterKinds.Project}'.");
            }

            if (string.IsNullOrEmpty(parameter.Key))
                context.Problems.Add($"{at} has no key.");
            else if (!identities.Add(parameter.Kind + "\n" + parameter.Key))
                context.Problems.Add($"{where} has parameter {parameter.Kind} '{parameter.Key}' more than once.");

            if (parameter.Value is null)
                context.Problems.Add($"{at} ({parameter.Kind} '{parameter.Key}') has no value.");
            else
                CheckValue(parameter.Value, $"{at}.value", context);
        }
    }

    private static void CheckValue(ValueNode? value, string where, Context context)
    {
        if (value is null) return;

        switch (value.Kind)
        {
            case ValueKinds.Ref:
                if (string.IsNullOrEmpty(value.Ref))
                    context.Problems.Add($"{where} is a ref with no target.");
                else if (!BuiltInRefs.IsBuiltIn(value.Ref) && !context.Nodes.ContainsKey(value.Ref!))
                    context.Problems.Add($"{where} refers to '{value.Ref}', which is neither a node nor a built-in.");
                break;

            case ValueKinds.Geometry:
                if (string.IsNullOrEmpty(value.Ref))
                    context.Problems.Add($"{where} is a geometry value with no hash.");
                else if (!context.Geometry.ContainsKey(value.Ref!))
                    context.Problems.Add($"{where} names geometry '{value.Ref}', which has no geometry entry.");
                break;
        }

        if (value.Members is not null)
        {
            foreach (var member in value.Members)
                CheckValue(member.Value, $"{where}.members['{member.Key}']", context);
        }

        if (value.Items is not null)
        {
            for (var i = 0; i < value.Items.Count; i++)
                CheckValue(value.Items[i], $"{where}.items[{i}]", context);
        }

        if (value.Entries is not null)
        {
            foreach (var entry in value.Entries)
                CheckValue(entry.Value, $"{where}.entries['{entry.Key}']", context);
        }
    }

    private sealed class Context
    {
        public Context(Dictionary<string, Node> nodes, Dictionary<string, GeometryBlob> geometry, List<string> problems)
        {
            Nodes = nodes;
            Geometry = geometry;
            Problems = problems;
        }

        public Dictionary<string, Node> Nodes { get; }

        public Dictionary<string, GeometryBlob> Geometry { get; }

        public List<string> Problems { get; }
    }
}
