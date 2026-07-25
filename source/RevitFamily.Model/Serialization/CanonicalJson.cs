using System;
using System.IO;
using System.Linq;
using System.Text;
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
    /// Write canonical JSON to <paramref name="path"/> as UTF-8 <b>without</b> a byte-order mark,
    /// creating the directory if needed.
    /// </summary>
    /// <remarks>
    /// The encoding is part of the contract, not an implementation detail: a BOM is three bytes
    /// that make an otherwise identical capture compare unequal, and .NET's default
    /// <c>UTF8Encoding</c> emits one. Every consumer getting this right independently is exactly
    /// the kind of duplication this library exists to remove — FamilyDiff already had to spell
    /// out <c>encoderShouldEmitUTF8Identifier: false</c> in its own serializer.
    /// </remarks>
    public static void WriteFile<T>(T value, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A destination path is required.", nameof(path));

        var json = Serialize(value);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(path, json, Utf8NoBom);
    }

    /// <summary>
    /// Read a file's text, tolerating a byte-order mark the writer would never have produced.
    /// Permissive on the way in, strict on the way out (docs/VISION.md).
    /// </summary>
    public static string ReadText(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A source path is required.", nameof(path));
        if (!File.Exists(path))
            throw new FileNotFoundException("Family JSON not found.", path);

        return File.ReadAllText(path);
    }

    /// <summary>Read and deserialize a file in one step.</summary>
    public static T ReadFile<T>(string path) => Deserialize<T>(ReadText(path));

    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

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
