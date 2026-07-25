using System;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace RevitFamily.Serialization;

/// <summary>
/// The canonical family JSON writer and reader. This is the contract: capturing an unchanged
/// family twice must produce identical bytes (docs/VISION.md, "Byte-identical capture"), and
/// that property is enforced here rather than by the extractors.
/// </summary>
/// <remarks>
/// <para>
/// Ported from <c>FamilyForge.Core\Manifest\CanonicalJsonSerializer.cs</c>, which proved the
/// property in FamilyForge's phase 0 spike. The only change is that it is generic: the original
/// was typed to <c>FamilyMetadata</c>, and schema v1 plus both legacy read models all need it.
/// </para>
/// <para>
/// <b>Do not consolidate the two options objects.</b> They look redundant and are not.
/// <see cref="SerializeOptions"/> carries the invariant double converters, which write G17 text
/// into the node tree. <see cref="OutputOptions"/> deliberately omits them, because by then the
/// numbers are already raw JSON text held by the nodes and re-emitting them through a converter
/// is neither needed nor correct. Merging the two loses G17 formatting and, with it, byte
/// identity. This is guarded by the determinism tests, not by the compiler.
/// </para>
/// </remarks>
public static class CanonicalJson
{
    private static readonly JsonSerializerOptions SerializeOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters =
        {
            new InvariantDoubleConverter(),
            new InvariantNonNullableDoubleConverter()
        }
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions DeserializeOptions = new()
    {
        // Load-bearing: legacy FamilyDiff .famref.json is PascalCase (Newtonsoft's default),
        // canonical output is camelCase. Case-insensitive matching is what lets one reader
        // accept both without a second set of POCOs.
        PropertyNameCaseInsensitive = true,
        Converters =
        {
            new InvariantDoubleConverter(),
            new InvariantNonNullableDoubleConverter()
        }
    };

    /// <summary>
    /// Serialize to canonical JSON: recursive ordinal key ordering, indented, camelCase, nulls
    /// omitted, relaxed escaping, invariant G17 doubles, LF line endings, single trailing LF.
    /// </summary>
    public static string Serialize<T>(T value)
    {
        var json = JsonSerializer.SerializeToNode(value, SerializeOptions);
        if (json is null)
            throw new JsonException("Serialization produced no JSON node.");

        var sorted = SortProperties(json);
        var output = sorted.ToJsonString(OutputOptions);

        output = output.Replace("\r\n", "\n");
        if (!output.EndsWith("\n", StringComparison.Ordinal))
            output += "\n";

        return output;
    }

    /// <summary>
    /// Read canonical JSON — or either legacy encoding, which case-insensitive property
    /// matching makes possible.
    /// </summary>
    public static T Deserialize<T>(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        return JsonSerializer.Deserialize<T>(json, DeserializeOptions)
               ?? throw new JsonException("Deserialization returned null.");
    }

    /// <summary>
    /// Recursively reorder every object's properties by ordinal key comparison. Ordinal, not
    /// culture-aware: a culture-sensitive sort would order keys differently on different
    /// machines, which is the exact failure this format exists to prevent. Array order is
    /// meaningful and is left alone.
    /// </summary>
    private static JsonNode SortProperties(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            var sorted = new JsonObject();
            foreach (var kvp in obj.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                sorted[kvp.Key] = kvp.Value != null ? SortProperties(kvp.Value.DeepClone()) : null;
            }
            return sorted;
        }

        if (node is JsonArray arr)
        {
            var sortedArr = new JsonArray();
            foreach (var element in arr)
            {
                sortedArr.Add(element != null ? SortProperties(element.DeepClone()) : null);
            }
            return sortedArr;
        }

        return node.DeepClone();
    }
}
