using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace sRvt.Serialization;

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
/// <see cref="Options.SerializeOptions"/> carries the invariant double converters, which write G17 text
/// into the node tree. <see cref="Options.OutputOptions"/> deliberately omits them, because by then the
/// numbers are already raw JSON text held by the nodes and re-emitting them through a converter
/// is neither needed nor correct. Merging the two loses G17 formatting and, with it, byte
/// identity. This is guarded by the determinism tests, not by the compiler.
/// </para>
/// <para>
/// Reading and writing throw <see cref="JsonLoadException"/> when System.Text.Json does not load.
/// </para>
/// </remarks>
public static class CanonicalJson
{
    /// <summary>
    /// Apart from the methods, so that System.Text.Json is first needed inside
    /// <see cref="JsonDependencies.Guard{T}"/>. A static field of the outer class can be set up before that.
    /// </summary>
    internal static class Options
    {
        internal static readonly JsonSerializerOptions SerializeOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters =
            {
                new InvariantDoubleConverter(),
                new InvariantNonNullableDoubleConverter()
            }
        }.WithRelaxedEscaping();

        internal static readonly JsonSerializerOptions OutputOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        }.WithRelaxedEscaping();

        internal static readonly JsonSerializerOptions DeserializeOptions = new()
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
    }

    /// <summary>
    /// Serialize to canonical JSON: recursive ordinal key ordering, indented, camelCase, nulls
    /// omitted, relaxed escaping, invariant G17 doubles, LF line endings, single trailing LF.
    /// </summary>
    public static string Serialize<T>(T value) => JsonDependencies.Guard(() => SerializeCore(value));

    private static string SerializeCore<T>(T value)
    {
        // Refused in the words of the stream writers, which refuse the same values (docs/FORMAT.md, "Limits").
        var json = CaptureLimits.Serializing(() => JsonSerializer.SerializeToNode(value, Options.SerializeOptions));
        if (json is null)
            throw new JsonException("Serialization produced no JSON node.");

        var sorted = SortProperties(json);
        var output = sorted.ToJsonString(Options.OutputOptions);

        output = output.Replace("\r\n", "\n");
        if (!output.EndsWith("\n", StringComparison.Ordinal))
            output += "\n";

        return output;
    }

    /// <summary>
    /// The text canonical JSON gives a number, the same on every runtime, for a caller that puts
    /// one inside a string or a key. NaN and the infinities are their names.
    /// </summary>
    public static string NumberText(double value) => InvariantDoubleConverter.Text(value);

    /// <summary>
    /// Read canonical JSON — or either legacy encoding, which case-insensitive property
    /// matching makes possible.
    /// </summary>
    public static T Deserialize<T>(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        return JsonDependencies.Guard(() => DeserializeCore<T>(json));
    }

    private static T DeserializeCore<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options.DeserializeOptions)
        ?? throw new JsonException("Deserialization returned null.");

    /// <summary>
    /// Write canonical JSON to <paramref name="destination"/> as UTF-8: the bytes of
    /// <see cref="Serialize{T}"/>, without holding the whole text in memory. The stream is left
    /// open. If serialization throws, part of the document may already have been written.
    /// </summary>
    public static void Write<T>(T value, Stream destination) => Write(value, destination, indented: true);

    /// <summary>As the other overload. Without <paramref name="indented"/> there is no white space but the last LF.</summary>
    public static void Write<T>(T value, Stream destination, bool indented)
    {
        if (destination is null) throw new ArgumentNullException(nameof(destination));

        JsonDependencies.Guard(() =>
        {
            CanonicalJsonStreamWriter.Write(value, destination, indented);
            return true;
        });
    }

    /// <summary>
    /// Write canonical JSON to <paramref name="path"/> as UTF-8 <b>without</b> a byte-order mark,
    /// creating the directory if needed. A path ending in <c>.gz</c> is written gzip-compressed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The encoding is part of the contract, not an implementation detail: a BOM is three bytes
    /// that make an otherwise identical capture compare unequal, and .NET's default
    /// <c>UTF8Encoding</c> emits one. Every consumer getting this right independently is exactly
    /// the kind of duplication this library exists to remove — FamilyDiff already had to spell
    /// out <c>encoderShouldEmitUTF8Identifier: false</c> in its own serializer.
    /// </para>
    /// <para>
    /// <b>Byte identity is defined on the decompressed bytes.</b> Those equal the plain file
    /// exactly. The compressed bytes repeat within one .NET runtime (the header carries no time or
    /// file name), but runtimes ship different deflate implementations, so Revit 2024 and
    /// Revit 2025 may compress the same capture differently. Never hash or compare a <c>.gz</c>.
    /// </para>
    /// <para>
    /// The document is written to a temporary file beside the target and moved into place once
    /// complete, so a failure leaves an existing file as it was. Being a new file, it is no longer
    /// shared with any hard link to the old one. Where that cannot be done (no room in the path for
    /// the temporary name, or a program holding the target open in a way that allows writing but
    /// not replacing) the target is overwritten in place instead. A value that cannot be serialized
    /// still leaves it untouched then, but a full disk, or a reader at that moment, does not see a
    /// whole file.
    /// </para>
    /// </remarks>
    public static void WriteFile<T>(T value, string path) => WriteFile(value, path, indented: true);

    /// <summary>
    /// As the other overload. Without <paramref name="indented"/> the file has the same keys, order, numbers
    /// and escapes, and no white space but the last LF.
    /// </summary>
    public static void WriteFile<T>(T value, string path, bool indented) =>
        WriteFile(path, destination => Write(value, destination, indented));

    /// <summary>The same way to a file, for any writer of a whole document.</summary>
    internal static void WriteFile(string path, Action<Stream> write) =>
        WriteFile(path!, write, path is not null && IsGzipPath(path) ? Container.Gzip : Container.None);

    /// <summary>
    /// The same way to a file, for a writer of a project capture in the line layout, which a path ending in <c>.zip</c>
    /// makes a package (<see cref="CapturePackageWriter"/>).
    /// </summary>
    internal static void WriteCaptureFile(string path, Action<Stream> write)
    {
        if (path is not null && PackageNames.IsPackagePath(path)) WriteFile(path, write, Container.Package);
        else WriteFile(path!, write); // which refuses null
    }

    private enum Container { None, Gzip, Package }

    private static void WriteFile(string path, Action<Stream> write, Container container)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A destination path is required.", nameof(path));

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var temporary = Path.Combine(directory ?? string.Empty, "~" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
        if (TryCreate(temporary) is not { } file)
        {
            // Once to nowhere first: opening the target empties it.
            WriteContent(new Nowhere(), container, write);
            using var target = OpenInPlace(path);
            WriteContent(target, container, write);
            return;
        }

        try
        {
            using (file)
                WriteContent(file, container, write);

            if (!TryMove(temporary, path))
            {
                using var source = new FileStream(temporary, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var target = OpenInPlace(path);
                source.CopyTo(target);
            }
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    /// <summary>The same UTF-8 JSON without indentation or line breaks. Keeps the order and the numbers, and escapes as canonical JSON does.</summary>
    public static byte[] Compact(byte[] json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        return JsonDependencies.Guard(() => CompactCore(json));
    }

    private static byte[] CompactCore(byte[] json)
    {
        // From a stream: the overload for bytes takes a ReadOnlyMemory, and so a reference to System.Memory.
        using var source = new MemoryStream(json);
        using var compact = new MemoryStream();
        using (var document = JsonDocument.Parse(source))
        using (var writer = new Utf8JsonWriter(compact, default(JsonWriterOptions).WithRelaxedEscaping()))
            document.WriteTo(writer);

        return compact.ToArray();
    }

    internal static bool IsGzipPath(string path) => path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);

    private static void WriteContent(Stream destination, Container container, Action<Stream> write)
    {
        // Every text written is checked as every reader checks it, so none is written that a reader refuses.
        if (container == Container.None)
        {
            write(CaptureLimits.CheckedForWriting(destination));
            return;
        }

        if (container == Container.Package)
        {
            using var package = new CapturePackageWriter(destination);
            write(CaptureLimits.CheckedForWriting(package));
            package.Finish();
            return;
        }

        using var gzip = new GZipStream(destination, CompressionLevel.Optimal, leaveOpen: true);
        write(CaptureLimits.CheckedForWriting(gzip));
    }

    private static FileStream OpenInPlace(string path) => new(path, FileMode.Create, FileAccess.Write, FileShare.Read);

    /// <summary>Null when the file cannot be created, most often because its path is too long.</summary>
    private static FileStream? TryCreate(string path)
    {
        try
        {
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool TryMove(string temporary, string path)
    {
        try
        {
            if (File.Exists(path))
                File.Replace(temporary, path, destinationBackupFileName: null);
            else
                File.Move(temporary, path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temporary file is not worth failing a finished write, or hiding a failed one's reason.
        }
    }

    /// <summary>
    /// Read a file's text, tolerating a byte-order mark the writer would never have produced.
    /// Permissive on the way in, strict on the way out (docs/VISION.md). Gzip, and the package of a
    /// project capture (<see cref="CapturePackage"/>), are recognized by their leading bytes, whatever the file is called.
    /// </summary>
    /// <remarks>
    /// Those two bytes are the only sign, so without a <c>.gz</c> name a compressed file cut to
    /// nothing or one byte, or damaged in the first two, is returned as the text it then looks
    /// like. With a <c>.gz</c> name anything that is not gzip is refused, plain JSON included.
    /// </remarks>
    /// <exception cref="IOException">
    /// The file is gzip but truncated, corrupt or made of several members, or is named <c>.gz</c>
    /// and is not gzip. Also when the text is not valid UTF-8.
    /// </exception>
    /// <exception cref="JsonException">
    /// The text breaks one of <see cref="CaptureLimits"/>, or holds half of a surrogate pair as an escape. It is
    /// refused as it is read, before the piece that breaks the limit is held whole.
    /// </exception>
    public static string ReadText(string path)
    {
        try
        {
            // The checks refuse a UTF-16 or UTF-32 mark before the reader would take it, and every byte is checked
            // before it is decoded, so the text is marked as checked for the readers it is handed to.
            using var content = CaptureLimits.Checked(OpenRead(path));
            using var reader = new StreamReader(content, StrictUtf8, detectEncodingFromByteOrderMarks: true);
            return CaptureLimits.MarkChecked(reader.ReadToEnd());
        }
        catch (InvalidDataException ex)
        {
            throw Corrupt(path, ex);
        }
        catch (DecoderFallbackException ex)
        {
            throw new IOException($"The file is not valid UTF-8: {path}", ex);
        }
    }

    /// <summary>
    /// Throws where <see cref="Encoding.UTF8"/> would put U+FFFD. It has to claim a byte-order mark: StreamReader
    /// skips the mark of the encoding it was given, and for any other it changes to one that does not throw.
    /// </summary>
    internal static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

    /// <summary>
    /// The bytes <see cref="ReadText"/> decodes, for a caller that cannot hold a whole file. A gzip file is
    /// checked to be complete before this returns. Its checksum is compared only when the stream gets to the
    /// end, and then a read throws <see cref="InvalidDataException"/> when it is wrong. The caller checks the UTF-8.
    /// </summary>
    /// <exception cref="IOException">As <see cref="ReadText"/>.</exception>
    public static Stream OpenRead(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A source path is required.", nameof(path));
        if (!File.Exists(path))
            throw new FileNotFoundException("Family JSON not found.", path);

        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (CapturePackage.IsZip(file))
                return CapturePackage.Open(file).OpenTextAndOwn();

            if (PackageNames.IsPackagePath(path))
                throw new IOException($"The file is named .zip but is not a ZIP: {path}");

            if (!GzipFile.IsGzip(file))
            {
                return IsGzipPath(path)
                    ? throw new IOException($"The file is named .gz but is not gzip: {path}")
                    : file;
            }

            GzipFile.RequireOneCompleteMember(file);
            return new GZipStream(file, CompressionMode.Decompress);
        }
        catch (InvalidDataException ex)
        {
            file.Dispose();
            throw Corrupt(path, ex);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>An IOException because that is what callers already handle for an unreadable file.</summary>
    private static IOException Corrupt(string path, InvalidDataException ex) =>
        new($"The {(PackageNames.IsPackagePath(path) ? "package" : "gzip file")} is truncated or corrupt: {path}", ex);

    /// <summary>Read and deserialize a file in one step.</summary>
    public static T ReadFile<T>(string path) => Deserialize<T>(ReadText(path));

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
