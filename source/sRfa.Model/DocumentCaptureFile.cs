using System;
using System.Text.Json;
using sRfa.Serialization;

namespace sRfa;

/// <summary>
/// Load and save entry points for a <see cref="DocumentCapture"/>, and the top-level
/// <c>kind</c> sniff that tells a capture from a family document.
/// </summary>
/// <remarks>
/// Lives in sRfa.Model, unlike the CLI's family dispatcher, because the adapter (writer) and the
/// CLI (reader) both need it and it adds no format sniffing for family files: a document without
/// <c>kind</c> is left to the family readers exactly as before.
/// </remarks>
public static class DocumentCaptureFile
{
    /// <summary>
    /// The document's top-level <c>kind</c>, or <c>null</c> when it has none — which means a family
    /// document, for back-compatibility with every family file already written. Also <c>null</c>
    /// when the root is not an object, so the family readers report that in their own words.
    /// The property name matches case-insensitively, as the deserializer does.
    /// </summary>
    /// <exception cref="JsonException">
    /// The text is not JSON, <c>kind</c> is not a string, or <c>kind</c> appears more than once
    /// under case-folding.
    /// </exception>
    public static string? DetectKind(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return null;

        string? kind = null;
        var found = false;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!string.Equals(property.Name, "kind", StringComparison.OrdinalIgnoreCase))
                continue;

            // The deserializer would bind one of them and drop the rest; which one is not
            // something detection should guess at.
            if (found)
                throw new JsonException("kind appears more than once (property names match regardless of case).");

            if (property.Value.ValueKind != JsonValueKind.String)
                throw new JsonException($"kind is {property.Value.ValueKind}; a document's kind must be a string.");

            kind = property.Value.GetString();
            found = true;
        }

        return kind;
    }

    /// <summary>Deserialize capture JSON. Does not validate; see <see cref="DocumentCaptureValidator"/>.</summary>
    public static DocumentCapture Parse(string json) => CanonicalJson.Deserialize<DocumentCapture>(json);

    /// <summary>Read and deserialize a capture file.</summary>
    public static DocumentCapture Read(string path) => Parse(CanonicalJson.ReadText(path));

    /// <summary>Write canonical JSON: UTF-8 without BOM, LF, sorted keys (<see cref="CanonicalJson.WriteFile{T}"/>).</summary>
    public static void Write(DocumentCapture capture, string path) => CanonicalJson.WriteFile(capture, path);
}
