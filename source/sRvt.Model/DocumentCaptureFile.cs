using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    /// <remarks>
    /// A scan of the top-level members that steps over their values, not a parse of the whole text: after
    /// <see cref="CaptureLimits.Check"/> the text is known to be one JSON value with valid strings, so counting brackets
    /// outside strings finds where each value ends. Only a name or a value that holds an escape is decoded, and only it.
    /// </remarks>
    private static string? DetectKindCore(string json)
    {
        CaptureLimits.Check(json);
        string? exact = null, other = null, otherName = null;
        var count = 0;
        ForEachRootMember(json, (open, close, value, end) =>
        {
            if (!IsName(json, open, close, "kind")) return;

            if (json[value] != '"')
                throw new JsonException($"kind is {KindOf(json[value])}; a document's kind must be a string.");

            var name = StringText(json, open, close);
            if (name == "kind") exact = StringText(json, value, end - 1);
            else if (otherName is null) (otherName, other) = (name, StringText(json, value, end - 1));
            count++;
        });

        // The check refuses a name given twice, so two of them differ in case, and a deserializer that matches names
        // without regard to case would bind one and drop the other. A project capture's readers refuse the file and
        // its validators report it, in the words below; for any other document, detection refuses it in those words.
        if (count > 1 && exact != DocumentKinds.Project)
            throw new JsonException(TopLevelNameProblem(otherName!) ?? $"The top-level name '{otherName}' is 'kind' in another case.");

        return exact ?? other;
    }

    /// <summary>
    /// Calls <paramref name="member"/> for each member of the top-level object of checked text, with the places of the
    /// quotes around its name and of the first character of its value and the one after it. Nothing for another root.
    /// </summary>
    private static void ForEachRootMember(string json, Action<int, int, int, int> member)
    {
        var i = SkipSpace(json, 0);
        if (i >= json.Length || json[i] != '{')
            return;

        i = SkipSpace(json, i + 1);
        while (i < json.Length && json[i] == '"')
        {
            var nameEnd = StringEnd(json, i);
            var value = SkipSpace(json, SkipSpace(json, nameEnd + 1) + 1); // past the colon
            var valueEnd = ValueEnd(json, value);
            member(i, nameEnd, value, valueEnd);
            i = SkipSpace(json, valueEnd);
            if (i < json.Length && json[i] == ',') i = SkipSpace(json, i + 1);
        }
    }

    /// <summary>The names of the top-level members of a project capture (<see cref="CaptureEntryReader.CaptureEnvelope"/>).</summary>
    private static readonly string[] TopLevelNames = typeof(CaptureEntryReader.CaptureEnvelope).GetProperties()
        .Select(p => p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), false)
            .OfType<System.Text.Json.Serialization.JsonPropertyNameAttribute>().FirstOrDefault()?.Name)
        .Where(name => name is not null)
        .Select(name => name!)
        .ToArray();

    /// <summary>
    /// What is wrong with <paramref name="name"/> as a top-level name of a project capture: null, or, when it is one of
    /// the names a capture has in another case (<c>Nodes</c>, <c>TABLES</c>), that it is. Some readers would take it for
    /// that member and others would not, so every reader of this library refuses it and the validators report it.
    /// </summary>
    public static string? TopLevelNameProblem(string name)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));

        foreach (var known in TopLevelNames)
        {
            if (name != known && string.Equals(name, known, StringComparison.OrdinalIgnoreCase))
                return $"The top-level name '{name}' is '{known}' in another case; a name is read as it is written (docs/FORMAT.md, \"Limits\").";
        }

        return null;
    }

    /// <summary>
    /// For each top-level name of checked <paramref name="json"/> that <see cref="TopLevelNameProblem"/> refuses, its
    /// problem, also when the name it varies is there too.
    /// </summary>
    internal static List<string> TopLevelNameProblems(string json)
    {
        var names = new List<string>();
        ForEachRootMember(json, (open, close, _, _) =>
        {
            // Only a name as long as a known one can be one in another case: the rest are not decoded.
            if (close - open - 1 <= 64 || json.IndexOf('\\', open + 1, close - open - 1) >= 0)
                names.Add(StringText(json, open, close));
        });

        var problems = new List<string>();
        foreach (var name in names)
        {
            if (TopLevelNameProblem(name) is { } problem) problems.Add(problem);
        }

        return problems;
    }

    /// <summary>Refuses a project capture with a top-level name that <see cref="TopLevelNameProblem"/> refuses.</summary>
    internal static void RequireTopLevelNames(string json)
    {
        if (TopLevelNameProblems(json) is { Count: > 0 } problems)
            throw new JsonException(problems[0]);
    }

    private static readonly char[] Brackets = { '"', '{', '[', '}', ']' };

    private static int SkipSpace(string json, int i)
    {
        while (i < json.Length && json[i] is ' ' or '\t' or '\n' or '\r') i++;
        return i;
    }

    /// <returns>The index of the quote that closes the string whose opening quote is at <paramref name="start"/>.</returns>
    private static int StringEnd(string json, int start)
    {
        var i = start + 1;
        while (true)
        {
            i = json.IndexOfAny(QuoteOrEscape, i);
            if (json[i] == '"') return i;
            i += 2; // an escape and the character it escapes; a \u escape's hex digits are plain characters
        }
    }

    private static readonly char[] QuoteOrEscape = { '"', '\\' };

    /// <returns>The index just past the value that starts at <paramref name="start"/>.</returns>
    private static int ValueEnd(string json, int start)
    {
        var c = json[start];
        if (c == '"') return StringEnd(json, start) + 1;
        if (c is not ('{' or '['))
        {
            // A number or a literal: it ends at the first character that is not part of one.
            var i = start + 1;
            while (i < json.Length && json[i] is not (',' or '}' or ']' or ' ' or '\t' or '\n' or '\r')) i++;
            return i;
        }

        var depth = 0;
        var at = start;
        while (true)
        {
            at = json.IndexOfAny(Brackets, at);
            switch (json[at])
            {
                case '"':
                    at = StringEnd(json, at) + 1;
                    continue;
                case '{' or '[':
                    depth++;
                    break;
                default:
                    if (--depth == 0) return at + 1;
                    break;
            }

            at++;
        }
    }

    /// <summary>Whether the JSON string between <paramref name="open"/> and <paramref name="close"/> is <paramref name="name"/>, ignoring case.</summary>
    private static bool IsName(string json, int open, int close, string name)
    {
        if (json.IndexOf('\\', open + 1, close - open - 1) < 0)
            return close - open - 1 == name.Length && string.Compare(json, open + 1, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0;

        return string.Equals(StringText(json, open, close), name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The text of the JSON string between the quotes at <paramref name="open"/> and <paramref name="close"/>.</summary>
    private static string StringText(string json, int open, int close)
    {
        var raw = json.Substring(open + 1, close - open - 1);
        return raw.IndexOf('\\') < 0 ? raw : CanonicalJson.Deserialize<string>(json.Substring(open, close - open + 1));
    }

    private static string KindOf(char first) => first switch
    {
        '{' => nameof(JsonValueKind.Object),
        '[' => nameof(JsonValueKind.Array),
        't' => nameof(JsonValueKind.True),
        'f' => nameof(JsonValueKind.False),
        'n' => nameof(JsonValueKind.Null),
        _ => nameof(JsonValueKind.Number)
    };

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
        // A name in another case is a problem the validator reports; every other reader refuses it, whatever binds it.
        if (!lenient) RequireTopLevelNames(json);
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
    /// and written bare. Zipped when the path ends in <c>.gz</c>, and a package (<see cref="CapturePackage"/>), which holds the
    /// same text in parts, when it ends in <c>.zip</c>. The same as <see cref="Save(DocumentCapture, string)"/>.
    /// </summary>
    /// <remarks>
    /// Like every write of version 2, this needs a writable temporary folder, also when the destination is a stream: the
    /// converted nodes and shapes are kept there, as plain JSON in a file nobody else can open, and deleted at the end.
    /// </remarks>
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
        RequireLinesInPackage(path, layout);
        CanonicalJson.WriteCaptureFile(path, destination => Write(capture, destination, layout));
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
            CaptureWriter.Write(capture, CaptureLimits.CheckedForWriting(destination), layout);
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

        RequireLinesInPackage(path, layout);
        CanonicalJson.WriteCaptureFile(path, destination => JsonDependencies.Guard(() =>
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

        RequireLinesInPackage(path, layout);
        CanonicalJson.WriteCaptureFile(path, destination => JsonDependencies.Guard(() =>
        {
            CaptureWriter.WriteText(() => CanonicalJson.OpenRead(sourcePath), () => CanonicalJson.ReadText(sourcePath), destination, layout);
            return true;
        }));
    }

    /// <summary>
    /// Copy the text of a capture that this library wrote to another file, byte for byte: plain, zipped for a path ending
    /// in <c>.gz</c>, or as a package for one ending in <c>.zip</c>. Unlike <see cref="SaveFile(string, string)"/> it
    /// writes no value again, which takes a fraction of the time.
    /// </summary>
    /// <param name="sourcePath">A capture, plain, zipped or a package. For a package it must be version 2 in the line layout.</param>
    /// <param name="path">As for <see cref="Save(DocumentCapture, string)"/>. Not <paramref name="sourcePath"/>.</param>
    /// <exception cref="IOException">As <see cref="CanonicalJson.ReadText"/>.</exception>
    /// <exception cref="JsonException">The text breaks a limit, or is to be a package and is not in the line layout.</exception>
    public static void CopyFile(string sourcePath, string path) =>
        CanonicalJson.WriteCaptureFile(path, destination => JsonDependencies.Guard(() =>
        {
            using var source = CanonicalJson.OpenRead(sourcePath);
            source.CopyTo(destination, 1 << 16);
            destination.Flush();
            return true;
        }));

    /// <summary>The parts of a package are made of lines, so it has one layout.</summary>
    private static void RequireLinesInPackage(string path, CaptureLayout layout)
    {
        if (layout != CaptureLayout.Lines && path is not null && PackageNames.IsPackagePath(path))
            throw new ArgumentException("A package (.zip) is always in the line layout.", nameof(layout));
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
