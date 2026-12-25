using System;
using System.Collections.Generic;
using System.Globalization;

namespace sRvt.Compose.Revit;

/// <summary>What the keys in a capture say about the objects of the target. Needs no Revit.</summary>
internal static class TargetKeys
{
    private const string GraphicsStyles = "GetGraphicsStyle";

    /// <summary>The key of the solid line pattern, which has no element and whose id the API gives.</summary>
    public static readonly string SolidPattern = BuiltInRefs.LinePattern("Solid");

    /// <summary>The negative id of any other built-in line pattern; null when the key is not one.</summary>
    public static int? LinePatternId(string key)
    {
        const string prefix = BuiltInRefs.LinePatternPrefix + "Id";
        return key.StartsWith(prefix, StringComparison.Ordinal)
               && int.TryParse(key.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? -id
            : null;
    }

    /// <summary>The graphics styles that came with a new category: source key to target id, paired by style type.</summary>
    /// <param name="source">The category in the source capture.</param>
    /// <param name="made">The new one, as a capture of the target would record it.</param>
    public static IReadOnlyDictionary<string, string> Companions(Node source, Node made)
    {
        var pairs = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Entries(source) is not { } wanted || Entries(made) is not { } found) return pairs;

        foreach (var style in wanted)
        {
            if (style.Value?.Ref is { } key && found.TryGetValue(style.Key, out var value) && value?.Ref is { } id)
                pairs[key] = id;
        }

        return pairs;
    }

    private static Dictionary<string, ValueNode>? Entries(Node node) =>
        node.Members.TryGetValue(GraphicsStyles, out var styles) ? styles.Entries : null;
}
