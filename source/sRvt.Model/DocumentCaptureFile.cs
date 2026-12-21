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
        CaptureLimits.Check(json);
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

    /// <summary>
    /// <see cref="Parse(string)"/> for a validator: faults in a version 2 file's declarations and values are left out
    /// (a value becomes the null value) rather than thrown, because the validator reports them with their paths.
    /// </summary>
    internal static DocumentCapture ParseForValidation(string json) =>
        JsonDependencies.Guard(() => Load(json, DocumentCaptureUpgrader.Default, refuseNewer: false, lenient: true));

    private static DocumentCapture Load(string json, DocumentCaptureUpgrader upgrader, bool refuseNewer, bool lenient = false)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        // Half of a surrogate pair, and a piece larger than a reader takes, are refused in the same words on every path.
        CaptureLimits.Check(json);
        if (!DocumentCaptureUpgrader.TryReadProjectVersion(json, out var declared))
            return CanonicalJson.Deserialize<DocumentCapture>(json);

        if (declared > upgrader.Target)
        {
            if (refuseNewer) throw upgrader.Newer(DocumentCaptureUpgrader.Text(declared));

            try
            {
                return Decoded(json, declared, lenient);
            }
            catch (JsonException ex)
            {
                // The version explains the failure; a token-type message from inside the body does not.
                throw upgrader.Newer(DocumentCaptureUpgrader.Text(declared), ex);
            }
        }

        // Version 2 changed how values are written, and the reader undoes that before any step runs; every step
        // works on the expanded form (docs/SCHEMA-V2-DESIGN.md, "Upgrade and compatibility").
        if (declared == upgrader.Target || upgrader.OnlyStamps(declared))
        {
            var capture = Decoded(json, declared, lenient);
            capture.SchemaVersion = upgrader.Target;
            return capture;
        }

        var expanded = declared >= CaptureCodec.Version ? CaptureCodec.DecodeText(json, lenient) : json;
        return CanonicalJson.Deserialize<DocumentCapture>(upgrader.Upgrade(expanded, declared));
    }

    /// <summary>The model of <paramref name="json"/>, decoded when its version has declared values.</summary>
    private static DocumentCapture Decoded(string json, int declared, bool lenient) =>
        declared >= CaptureCodec.Version
            ? CaptureCodec.ReadModel(json, lenient)
            : CanonicalJson.Deserialize<DocumentCapture>(json);

    /// <summary>
    /// Write version 2 in the line layout (docs/FORMAT.md): UTF-8 without BOM, LF, sorted keys, values declared once
    /// and written bare. Zipped when the path ends in <c>.gz</c>. The same as <see cref="Save(DocumentCapture, string)"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The capture is not at <see cref="SchemaVersions.DocumentCaptureCurrent"/>, as after
    /// <see cref="Parse(string)"/> of a newer file. Nothing is written: the file would claim a
    /// version whose data this library has already dropped.
    /// </exception>
    /// <exception cref="JsonException">A value is a JSON null, which version 2 cannot tell from the null value.</exception>
    public static void Write(DocumentCapture capture, string path) => Save(capture, path, CaptureLayout.Lines);

    /// <summary>
    /// As <see cref="Write(DocumentCapture, string)"/>: the line layout, whether the path ends in <c>.gz</c> or not. One
    /// layout serves both, because a line per node costs almost nothing over no white space at all.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="Write(DocumentCapture, string)"/>.</exception>
    /// <exception cref="JsonException">As <see cref="Write(DocumentCapture, string)"/>.</exception>
    public static void Save(DocumentCapture capture, string path) => Save(capture, path, CaptureLayout.Lines);

    /// <summary>As <see cref="Save(DocumentCapture, string)"/>, in <paramref name="layout"/>.</summary>
    /// <exception cref="InvalidOperationException">As <see cref="Write(DocumentCapture, string)"/>.</exception>
    /// <exception cref="JsonException">As <see cref="Write(DocumentCapture, string)"/>.</exception>
    public static void Save(DocumentCapture capture, string path, CaptureLayout layout)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));

        RequireCurrent(capture);
        CanonicalJson.WriteFile(path, destination => Write(capture, destination, layout));
    }

    /// <summary>As <see cref="Save(DocumentCapture, string, CaptureLayout)"/>, to a stream, which is left open.</summary>
    /// <exception cref="InvalidOperationException">As <see cref="Write(DocumentCapture, string)"/>.</exception>
    /// <exception cref="JsonException">As <see cref="Write(DocumentCapture, string)"/>.</exception>
    public static void Write(DocumentCapture capture, Stream destination, CaptureLayout layout)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));
        if (destination is null) throw new ArgumentNullException(nameof(destination));

        RequireCurrent(capture);
        JsonDependencies.Guard(() =>
        {
            CaptureWriter.Write(capture, destination, layout);
            return true;
        });
    }

    /// <summary>
    /// Write the JSON of a project capture of version 1 or 2 as version 2, in the line layout. The declarations are
    /// derived again from the content, so only the encoding and the white space can change. What this library does not
    /// know stays, unlike with <see cref="Save(DocumentCapture, string)"/>.
    /// </summary>
    /// <param name="json">A project capture, such as a text that <see cref="Parse(string)"/> has read. It is not validated.</param>
    /// <param name="path">As for <see cref="Save(DocumentCapture, string)"/>.</param>
    /// <exception cref="JsonException">Not a project capture of version 1 or 2, or a value with no version 2 encoding.</exception>
    public static void SaveText(string json, string path) => SaveText(json, path, CaptureLayout.Lines);

    /// <summary>As <see cref="SaveText(string, string)"/>, in <paramref name="layout"/>.</summary>
    /// <exception cref="JsonException">As <see cref="SaveText(string, string)"/>.</exception>
    public static void SaveText(string json, string path, CaptureLayout layout)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        CanonicalJson.WriteFile(path, destination => JsonDependencies.Guard(() =>
        {
            CaptureWriter.WriteText(() => new StringUtf8Stream(json), () => json, destination, layout);
            return true;
        }));
    }

    /// <summary>
    /// As <see cref="SaveText(string, string)"/>, for the JSON in the file <paramref name="sourcePath"/>, plain or zipped,
    /// which is read twice, an entry at a time.
    /// </summary>
    /// <param name="sourcePath">A project capture, such as a file that <see cref="DocumentCaptureValidator.ValidateFile"/> has read. It is not validated.</param>
    /// <param name="path">As for <see cref="Save(DocumentCapture, string)"/>. Not <paramref name="sourcePath"/>.</param>
    /// <exception cref="IOException">As <see cref="CanonicalJson.ReadText"/>.</exception>
    /// <exception cref="JsonException">As <see cref="SaveText(string, string)"/>.</exception>
    public static void SaveFile(string sourcePath, string path) => SaveFile(sourcePath, path, CaptureLayout.Lines);

    /// <summary>As <see cref="SaveFile(string, string)"/>, in <paramref name="layout"/>.</summary>
    /// <exception cref="IOException">As <see cref="CanonicalJson.ReadText"/>.</exception>
    /// <exception cref="JsonException">As <see cref="SaveText(string, string)"/>.</exception>
    public static void SaveFile(string sourcePath, string path, CaptureLayout layout)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new ArgumentException("A source path is required.", nameof(sourcePath));

        CanonicalJson.WriteFile(path, destination => JsonDependencies.Guard(() =>
        {
            CaptureWriter.WriteText(() => CanonicalJson.OpenRead(sourcePath), () => CanonicalJson.ReadText(sourcePath), destination, layout);
            return true;
        }));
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
