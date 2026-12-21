using System;
using System.IO;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// Load and save entry points for a <see cref="DocumentCapture"/>, and the top-level
/// <c>kind</c> sniff that tells a capture from a family document.
/// </summary>
/// <remarks>
/// Lives in sRvt.Model, unlike the CLI's family dispatcher, because the adapter (writer) and the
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

        return JsonDependencies.Guard(() => DetectKindCore(json));
    }

    private static string? DetectKindCore(string json)
    {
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

    /// <summary>
    /// Deserialize capture JSON, upgrading an older schema first. Does not validate; see
    /// <see cref="DocumentCaptureValidator"/>.
    /// </summary>
    /// <remarks>
    /// <b>A newer schema is not refused here</b>, so that the validator can report the version
    /// among the file's other problems: the result keeps the newer
    /// <see cref="DocumentCapture.SchemaVersion"/> and may lack data this library does not know. A
    /// caller that uses the capture rather than validating it wants <see cref="Read"/>.
    /// </remarks>
    /// <exception cref="JsonException">
    /// The text is not a capture, or its <c>schemaVersion</c> is not usable; see
    /// <see cref="DocumentCaptureUpgrader.ReadDeclaredVersion"/>. A document of another
    /// <c>kind</c> is exempt from every version rule, so the validator can report the kind.
    /// </exception>
    /// <exception cref="NotSupportedException">The capture is newer, and its shape does not fit this model.</exception>
    public static DocumentCapture Parse(string json) =>
        JsonDependencies.Guard(() => Parse(json, DocumentCaptureUpgrader.Default));

    /// <summary><see cref="Parse(string)"/> with a chosen upgrade chain.</summary>
    public static DocumentCapture Parse(string json, DocumentCaptureUpgrader upgrader)
    {
        if (upgrader is null) throw new ArgumentNullException(nameof(upgrader));

        return JsonDependencies.Guard(() => Load(json, upgrader, refuseNewer: false));
    }

    /// <summary>Read and deserialize a capture file, upgrading an older schema and refusing a newer one.</summary>
    /// <exception cref="JsonException">As <see cref="Parse(string)"/>.</exception>
    /// <exception cref="NotSupportedException">The capture's schema is newer than this library reads.</exception>
    public static DocumentCapture Read(string path) =>
        JsonDependencies.Guard(() => Load(CanonicalJson.ReadText(path), DocumentCaptureUpgrader.Default, refuseNewer: true));

    private static DocumentCapture Load(string json, DocumentCaptureUpgrader upgrader, bool refuseNewer)
    {
        if (!DocumentCaptureUpgrader.TryReadProjectVersion(json, out var declared))
            return CanonicalJson.Deserialize<DocumentCapture>(json);

        if (refuseNewer || declared <= upgrader.Target)
            return CanonicalJson.Deserialize<DocumentCapture>(upgrader.Upgrade(json, declared));

        try
        {
            return CanonicalJson.Deserialize<DocumentCapture>(json);
        }
        catch (JsonException ex)
        {
            // The version explains the failure; a token-type message from inside the body does not.
            throw upgrader.Newer(DocumentCaptureUpgrader.Text(declared), ex);
        }
    }

    /// <summary>Write canonical JSON: UTF-8 without BOM, LF, sorted keys (<see cref="CanonicalJson.WriteFile{T}"/>).</summary>
    /// <exception cref="InvalidOperationException">
    /// The capture is not at <see cref="SchemaVersions.DocumentCaptureCurrent"/>, as after
    /// <see cref="Parse(string)"/> of a newer file. Nothing is written: the file would claim a
    /// version whose data this library has already dropped.
    /// </exception>
    public static void Write(DocumentCapture capture, string path) => Write(capture, path, indented: true);

    /// <summary>
    /// As <see cref="Write(DocumentCapture, string)"/>, but a path ending in <c>.gz</c> is written without
    /// indentation. Nobody reads a zipped file as it is, and the indentation is most of a large capture.
    /// Any other path gets the readable form.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="Write(DocumentCapture, string)"/>.</exception>
    public static void Save(DocumentCapture capture, string path) => Write(capture, path, indented: !CanonicalJson.IsGzipPath(path));

    /// <summary>
    /// Write the JSON of a capture as it is, in the layout <see cref="Save"/> would choose: only the white space
    /// can change. What this library does not know stays, unlike with <see cref="Save"/>.
    /// </summary>
    /// <param name="json">Well-formed JSON, such as a text that <see cref="Parse(string)"/> has read. It is not checked.</param>
    /// <param name="path">As for <see cref="Save"/>.</param>
    public static void SaveText(string json, string path)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        CanonicalJson.WriteFile(path, destination => JsonLayout.Write(json, destination, indented: !CanonicalJson.IsGzipPath(path)));
    }

    /// <summary>
    /// As <see cref="SaveText"/>, for the JSON in the file <paramref name="sourcePath"/>, plain or zipped, which is read
    /// a part at a time. Only the white space can change.
    /// </summary>
    /// <param name="sourcePath">Well-formed JSON, such as a file that <see cref="DocumentCaptureValidator.ValidateFile"/> has read. It is not checked.</param>
    /// <param name="path">As for <see cref="Save"/>. Not <paramref name="sourcePath"/>.</param>
    /// <exception cref="IOException">As <see cref="CanonicalJson.ReadText"/>.</exception>
    public static void SaveFile(string sourcePath, string path)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new ArgumentException("A source path is required.", nameof(sourcePath));

        CanonicalJson.WriteFile(path, destination =>
        {
            using var source = CanonicalJson.OpenRead(sourcePath);
            // As CanonicalJson.ReadText decodes.
            using var reader = new StreamReader(source, CanonicalJson.StrictUtf8, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 16);
            JsonLayout.Write(reader, destination, indented: !CanonicalJson.IsGzipPath(path));
        });
    }

    private static void Write(DocumentCapture capture, string path, bool indented)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));

        RequireCurrent(capture);
        CanonicalJson.WriteFile(capture, path, indented);
    }

    /// <summary>Nothing is written of a capture at another version: the file would claim a version whose data this library has already dropped.</summary>
    internal static void RequireCurrent(DocumentCapture capture)
    {
        if (capture.SchemaVersion != SchemaVersions.DocumentCaptureCurrent)
        {
            throw new InvalidOperationException(
                $"This project capture is schema v{DocumentCaptureUpgrader.Text(capture.SchemaVersion)}, and this library "
                + $"writes only v{DocumentCaptureUpgrader.Text(SchemaVersions.DocumentCaptureCurrent)}.");
        }
    }
}
