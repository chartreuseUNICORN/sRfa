// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace sRvt.Serialization;

/// <summary>What a part of a package holds.</summary>
public enum CapturePartKind
{
    /// <summary>The capture without its nodes and shapes: the document, declarations, coverage, scope and warnings.</summary>
    Envelope,

    /// <summary>Where each node is, and its content hash.</summary>
    Objects,

    /// <summary>The nodes without a class.</summary>
    Nodes,

    /// <summary>The nodes of one class.</summary>
    Table,

    /// <summary>Some of the shapes, in key order.</summary>
    Geometry
}

/// <summary>One part of a package, as its manifest describes it.</summary>
public sealed class CapturePart
{
    /// <summary>Its name in the ZIP.</summary>
    public string Path { get; internal set; } = "";

    public CapturePartKind Kind { get; internal set; }

    /// <summary>The class of a <see cref="CapturePartKind.Table"/>; otherwise null.</summary>
    public string? Class { get; internal set; }

    /// <summary>How many nodes or shapes it holds.</summary>
    public int Count { get; internal set; }

    /// <summary>Its bytes once unpacked.</summary>
    public long Length { get; internal set; }

    /// <summary>The SHA-256 of those bytes, 64 lowercase hexadecimal digits.</summary>
    public string Sha256 { get; internal set; } = "";

    /// <summary>The first key of a <see cref="CapturePartKind.Geometry"/>; otherwise null.</summary>
    public string? First { get; internal set; }
}

/// <summary>Where a node is in a package, and the hash of its content.</summary>
public sealed class CaptureObject
{
    internal CaptureObject(CapturePart part, string hash, long offset, int length) => (Part, Hash, Offset, Length) = (part, hash, offset, length);

    public CapturePart Part { get; }

    /// <summary>
    /// The hash of what the node says, 32 lowercase hexadecimal digits. Nodes with the same content have the same hash in
    /// any two captures, whatever else those hold (docs/FORMAT.md, "Packages").
    /// </summary>
    public string Hash { get; }

    /// <summary>Where the node's value starts in the unpacked part, in bytes.</summary>
    public long Offset { get; }

    /// <summary>The bytes of the value.</summary>
    public int Length { get; }
}

/// <summary>
/// A capture written as a package (docs/FORMAT.md, "Packages"): a ZIP whose parts are opened one at a time, so that a
/// reader unpacks only what it needs. <see cref="CaptureFileSource"/> reads single nodes and shapes from one.
/// </summary>
/// <remarks>Not safe for use by several threads at once, and one part is read at a time.</remarks>
public sealed class CapturePackage : IDisposable
{
    private readonly FileStream _file;
    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries;

    private CapturePackage(FileStream file, ZipArchive zip)
    {
        _file = file;
        _zip = zip;
        _entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            if (_entries.ContainsKey(entry.FullName)) throw new InvalidDataException($"The part '{entry.FullName}' is there twice.");
            _entries.Add(entry.FullName, entry);
        }

        if (!_entries.TryGetValue(PackageNames.Manifest, out var manifest))
            throw new IOException($"The file is a ZIP but not a package of a capture; it has no {PackageNames.Manifest}: {file.Name}");
        Parts = CapturePackageManifest.Read(manifest);
        foreach (var part in Parts)
        {
            if (!_entries.ContainsKey(part.Path)) throw new InvalidDataException($"The part '{part.Path}' is missing.");
        }
    }

    /// <summary>The parts, in the order of the manifest.</summary>
    public IReadOnlyList<CapturePart> Parts { get; }

    /// <summary>Whether the file starts as a ZIP does.</summary>
    /// <exception cref="IOException">It cannot be read.</exception>
    public static bool IsPackage(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return IsZip(file);
    }

    /// <exception cref="IOException">It cannot be read, is not a package, or is truncated or corrupt.</exception>
    /// <exception cref="NotSupportedException">It is of a newer package version than this library reads.</exception>
    public static CapturePackage Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A source path is required.", nameof(path));
        return JsonDependencies.Guard(() => Open(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)));
    }

    /// <summary>Takes over <paramref name="file"/>, which is closed when this fails.</summary>
    internal static CapturePackage Open(FileStream file)
    {
        ZipArchive? zip = null;
        try
        {
            file.Position = 0;
            zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            return new CapturePackage(file, zip);
        }
        catch (Exception exception)
        {
            zip?.Dispose();
            file.Dispose();
            if (IsDamage(exception)) throw Corrupt(file.Name, exception);
            throw;
        }
    }

    /// <summary>True for a file that starts with the header of a ZIP entry, or that is an empty ZIP. Rewinds it.</summary>
    internal static bool IsZip(FileStream file)
    {
        file.Position = 0;
        var isZip = file.ReadByte() == 'P' && file.ReadByte() == 'K' && (file.ReadByte(), file.ReadByte()) is (3, 4) or (5, 6);
        file.Position = 0;
        return isZip;
    }

    /// <summary>
    /// The bytes of a part, unpacked as they are read. At its end a read throws <see cref="InvalidDataException"/> when
    /// they are not those the manifest describes.
    /// </summary>
    /// <exception cref="InvalidDataException">The part is damaged.</exception>
    public Stream OpenPart(CapturePart part)
    {
        if (part is null) throw new ArgumentNullException(nameof(part));
        return new PartStream(_entries[part.Path].Open(), part, 0, 0);
    }

    /// <summary>
    /// The whole capture as text: exactly the version 2 text in the line layout that the package was made from.
    /// Disposing it leaves this open.
    /// </summary>
    /// <exception cref="InvalidDataException">A part is damaged. Also thrown while reading.</exception>
    public Stream OpenText() => new JoinedStream(Pieces(), null);

    /// <summary>As <see cref="OpenText()"/>, closing this with the stream.</summary>
    internal Stream OpenTextAndOwn() => new JoinedStream(Pieces(), this);

    /// <summary>The nodes: for each key where it is and the hash of its content.</summary>
    /// <exception cref="IOException">The index is damaged, or does not fit the parts.</exception>
    /// <exception cref="JsonException">A key is in two places.</exception>
    public IReadOnlyDictionary<string, CaptureObject> ReadObjects() => JsonDependencies.Guard(() =>
    {
        try
        {
            using var stream = new MemoryStream(Whole(CapturePartKind.Objects));
            return ReadObjects(stream);
        }
        catch (Exception exception) when (exception is not JsonTextRefusedException && (IsDamage(exception) || exception is JsonException))
        {
            throw Corrupt(_file.Name, exception);
        }
    });

    private Dictionary<string, CaptureObject> ReadObjects(Stream json)
    {
        var tables = new Dictionary<string, CapturePart>(StringComparer.Ordinal);
        CapturePart? classless = null;
        foreach (var part in Parts)
        {
            if (part.Kind == CapturePartKind.Nodes) classless = part;
            else if (part.Kind == CapturePartKind.Table) tables[part.Class!] = part;
        }

        var objects = new Dictionary<string, CaptureObject>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(json);
        Section(document.RootElement.GetProperty(CaptureEntryReader.NodesName), classless);
        foreach (var table in document.RootElement.GetProperty(CaptureCodec.TablesName).EnumerateObject())
        {
            if (!tables.TryGetValue(table.Name, out var part)) throw new InvalidDataException($"The index names the table '{table.Name}', which has no part.");
            Section(table.Value, part);
        }

        if (objects.Count != Parts.Where(p => p.Kind is CapturePartKind.Nodes or CapturePartKind.Table).Sum(p => (long)p.Count))
            throw new InvalidDataException("The index does not have the nodes that the parts have.");
        return objects;

        void Section(JsonElement rows, CapturePart? part)
        {
            foreach (var row in rows.EnumerateObject())
            {
                if (part is null) throw new InvalidDataException("The index names nodes without a class, which have no part.");
                var (hash, offset, length) = (row.Value[0].GetString() ?? "", row.Value[1].GetInt64(), row.Value[2].GetInt32());
                if (row.Value.GetArrayLength() != 3 || offset < 0 || length < 1 || length > CaptureLimits.MaxEntryBytes || offset > part.Length - length)
                    throw new InvalidDataException($"The index has a place for '{row.Name}' that is not in its part.");
                if (objects.ContainsKey(row.Name))
                    throw new JsonTextRefusedException($"The key '{row.Name}' is in two places; a key is in one place only.");
                objects.Add(row.Name, new CaptureObject(part, hash, offset, length));
            }
        }
    }

    /// <summary>
    /// How the index differs from the one the nodes give: the validators ask this of a package whose text is valid. The
    /// first few only.
    /// </summary>
    internal static List<string> IndexProblems(string path)
    {
        const int most = 20;
        using var package = Open(path);
        byte[] right;
        using (var writer = new CapturePackageWriter(new Nowhere()))
        {
            using (var text = package.OpenText())
                text.CopyTo(writer, 1 << 16);
            writer.Finish();
            right = writer.Index;
        }

        var problems = new List<string>();
        var stated = package.ReadObjects();
        foreach (var pair in package.ReadObjects(new MemoryStream(right)))
        {
            if (!stated.TryGetValue(pair.Key, out var found) || found.Part != pair.Value.Part || found.Offset != pair.Value.Offset || found.Length != pair.Value.Length)
                problems.Add($"{PackageNames.Objects} does not give the place of '{pair.Key}'.");
            else if (found.Hash != pair.Value.Hash)
                problems.Add($"{PackageNames.Objects} gives '{pair.Key}' the hash {found.Hash}; its content has {pair.Value.Hash}.");
            if (problems.Count == most) break;
        }

        return problems;
    }

    /// <summary>The bytes of the one part of a kind that every package has one of.</summary>
    internal byte[] Whole(CapturePartKind kind)
    {
        // The manifest has made sure that there is one, and that it is not too long to hold.
        var part = Parts.First(p => p.Kind == kind);
        using var stream = OpenPart(part);
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>
    /// The envelope with the rows of each part where they were: a part is a JSON object of its own, so its braces go,
    /// and what was between two parts comes back.
    /// </summary>
    private IEnumerable<Stream> Pieces()
    {
        var envelope = Whole(CapturePartKind.Envelope);
        var (start, depth, placed) = (0, 0, 0);
        for (var at = 0; at < envelope.Length;)
        {
            var end = Array.IndexOf(envelope, (byte)'\n', at);
            if (end < 0) end = envelope.Length;
            var length = end - at;
            var comma = length > 0 && envelope[end - 1] == (byte)',';
            var bare = comma ? length - 1 : length;
            if (depth == 1 && Placeholder(envelope, at, bare) is { } name)
            {
                var parts = Parts.Where(p => name == Holder(p.Kind)).ToList();
                if (parts.Count > 0)
                {
                    yield return new MemoryStream(envelope, start, at + bare - 1 - start, writable: false); // up to the {
                    for (var i = 0; i < parts.Count; i++)
                    {
                        var part = parts[i];
                        if (part.Kind == CapturePartKind.Table)
                        {
                            var head = new MemoryStream();
                            PackageNames.WriteAscii(head, i == 0 ? "\n" : ",\n");
                            PackageNames.WriteQuoted(head, part.Class!);
                            PackageNames.WriteAscii(head, ":{\n");
                            head.Position = 0;
                            yield return head;
                        }
                        else
                        {
                            yield return Ascii(i == 0 ? "\n" : ",\n");
                        }

                        yield return new PartStream(_entries[part.Path].Open(), part, 2, 3);
                        if (part.Kind == CapturePartKind.Table) yield return Ascii("\n}");
                    }

                    yield return Ascii("\n");
                    placed += parts.Count;
                    start = at + bare - 1; // from the }
                }
            }
            else if (bare == 1 && envelope[at] is (byte)'}' or (byte)']')
            {
                depth--;
            }
            else if (length > 0 && envelope[end - 1] is (byte)'{' or (byte)'[')
            {
                depth++;
            }

            at = end + 1;
        }

        if (placed != Parts.Count(p => Holder(p.Kind) is not null))
            throw new InvalidDataException($"{PackageNames.Envelope} does not have a place for every part.");
        yield return new MemoryStream(envelope, start, envelope.Length - start, writable: false);
    }

    private static Stream Ascii(string text) => new MemoryStream(Encoding.ASCII.GetBytes(text), writable: false);

    /// <summary>The top-level member that the rows of a part are in, or null when they are in none.</summary>
    private static string? Holder(CapturePartKind kind) => kind switch
    {
        CapturePartKind.Nodes => CaptureEntryReader.NodesName,
        CapturePartKind.Table => CaptureCodec.TablesName,
        CapturePartKind.Geometry => CaptureEntryReader.GeometryName,
        _ => null
    };

    private static string? Placeholder(byte[] text, int at, int length)
    {
        foreach (var name in new[] { CaptureEntryReader.NodesName, CaptureCodec.TablesName, CaptureEntryReader.GeometryName })
        {
            if (length == name.Length + 5 && Encoding.ASCII.GetString(text, at, length) == "\"" + name + "\":{}") return name;
        }

        return null;
    }

    /// <summary>What the ZIP classes, and the readers of the manifest and the index, throw for a file that is damaged.</summary>
    internal static bool IsDamage(Exception exception) => exception is InvalidDataException or EndOfStreamException or ArgumentException
        or InvalidOperationException or FormatException or KeyNotFoundException or IndexOutOfRangeException or OverflowException;

    /// <summary>An IOException because that is what callers already handle for an unreadable file.</summary>
    internal static IOException Corrupt(string path, Exception cause) => new($"The package is truncated or corrupt: {path}", cause);

    public void Dispose()
    {
        _zip.Dispose();
        _file.Dispose();
    }

    /// <summary>
    /// A part without some bytes at its start and end, which must be an object's brackets as the writer puts them. It
    /// checks length and hash, since the ZIP classes do not compare the checksum of an entry.
    /// </summary>
    private sealed class PartStream(Stream inner, CapturePart part, int skip, int cut) : ReadOnlyStream
    {
        private readonly IncrementalHash _sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long _done;
        private bool _checked;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_checked || count == 0) return 0;
            if (_done == 0 && skip > 0) Expect("{\n");

            var read = 0;
            var left = part.Length - cut - _done;
            if (left > 0)
            {
                read = inner.Read(buffer, offset, (int)Math.Min(count, left));
                if (read == 0) throw Damaged();
                _sha.AppendData(buffer, offset, read);
                _done += read;
            }

            // With the last bytes and not after them: a reader that knows the length may not read again.
            if (_done >= part.Length - cut) End();
            return read;
        }

        private void End()
        {
            if (cut > 0) Expect("\n}\n");
            if (_done != part.Length || inner.ReadByte() >= 0 || PackageNames.Hex(_sha.GetHashAndReset(), 32) != part.Sha256) throw Damaged();
            _checked = true;
        }

        private void Expect(string text)
        {
            var one = new byte[1];
            foreach (var c in text)
            {
                if (inner.Read(one, 0, 1) != 1 || one[0] != (byte)c) throw Damaged();
                _sha.AppendData(one, 0, 1);
                _done++;
            }
        }

        private InvalidDataException Damaged() => new($"The part '{part.Path}' is not as the manifest describes it.");

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                _sha.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class JoinedStream(IEnumerable<Stream> pieces, IDisposable? owned) : ReadOnlyStream
    {
        private readonly IEnumerator<Stream> _pieces = pieces.GetEnumerator();
        private Stream? _piece;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0) return 0;
            while (true)
            {
                if (_piece is null)
                {
                    if (!_pieces.MoveNext()) return 0;
                    _piece = _pieces.Current;
                }

                var read = _piece.Read(buffer, offset, count);
                if (read > 0) return read;
                _piece.Dispose();
                _piece = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _piece?.Dispose();
                _pieces.Dispose();
                owned?.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>The names in a package, and small helpers of its reader and writer.</summary>
internal static class PackageNames
{
    public const string Manifest = "manifest.json";
    public const string Envelope = "capture.json";
    public const string Objects = "objects.json";
    public const string Nodes = "nodes.json";

    public const string Extension = ".zip";

    private const int MostNameChars = 120;

    public static bool IsPackagePath(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    public static string Geometry(IEnumerable<CapturePart> before) =>
        string.Format(CultureInfo.InvariantCulture, "geometry/{0:D4}.json", before.Count(p => p.Kind == CapturePartKind.Geometry) + 1);

    /// <summary>
    /// A name for the table of a class that every file system takes, so that a package can be unpacked anywhere. The
    /// manifest says which class it is, since the name may not.
    /// </summary>
    public static string Table(string type, HashSet<string> taken)
    {
        var name = new StringBuilder("tables/");
        foreach (var c in type.Length > MostNameChars ? type.Substring(0, MostNameChars) : type)
            name.Append(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '+' or '-' ? c : '_');
        var path = name + ".json";
        for (var i = 2; !taken.Add(path); i++)
            path = string.Format(CultureInfo.InvariantCulture, "{0}~{1}.json", name, i);
        return path;
    }

    public static string Hex(byte[] bytes, int count)
    {
        const string digits = "0123456789abcdef";
        var hex = new char[count * 2];
        for (var i = 0; i < count; i++) (hex[2 * i], hex[2 * i + 1]) = (digits[bytes[i] >> 4], digits[bytes[i] & 15]);
        return new string(hex);
    }

    /// <summary>A string as a capture writes it.</summary>
    public static void WriteQuoted(Stream destination, string text)
    {
        using var writer = new Utf8JsonWriter(destination, CaptureCodec.WriterOptions);
        writer.WriteStringValue(text);
    }

    public static string Unquote(byte[] json, int offset, int count) =>
        JsonSerializer.Deserialize<string>(Encoding.UTF8.GetString(json, offset, count)) ?? throw new JsonException("A key is null.");

    public static void WriteAscii(Stream destination, string text)
    {
        foreach (var c in text) destination.WriteByte((byte)c);
    }
}

/// <summary>Reads and writes <c>manifest.json</c>.</summary>
internal static class CapturePackageManifest
{
    public const string Format = "srvt-package";
    public const int Version = 1;

    /// <summary>Far more than the parts of a real capture take: some 200 bytes each, a part for each class.</summary>
    private const int MostBytes = 16 << 20;

    /// <summary>The most a part may hold that is read whole. The index takes some 80 bytes a node.</summary>
    private const int MostWholeBytes = 512 << 20;

    public static void Write(Stream destination, IEnumerable<CapturePart> parts)
    {
        using var list = new MemoryStream();
        WriteParts(list, parts);
        var hash = Hash(list.GetBuffer(), (int)list.Length);
        PackageNames.WriteAscii(destination, $"{{\n\"format\":\"{Format}\",\n\"formatVersion\":{Version},\n\"parts\":");
        destination.Write(list.GetBuffer(), 0, (int)list.Length);
        PackageNames.WriteAscii(destination, $",\n\"partsSha256\":\"{hash}\"\n}}\n");
    }

    private static string Hash(byte[] bytes, int length)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(bytes, 0, length);
        return PackageNames.Hex(sha.GetHashAndReset(), 32);
    }

    private static void WriteParts(Stream destination, IEnumerable<CapturePart> parts)
    {
        destination.WriteByte((byte)'[');
        var separator = "\n";
        foreach (var part in parts)
        {
            PackageNames.WriteAscii(destination, separator);
            using (var writer = new Utf8JsonWriter(destination, CaptureCodec.WriterOptions))
            {
                writer.WriteStartObject();
                if (part.Class is not null) writer.WriteString("class", part.Class);
                if (part.Count > 0) writer.WriteNumber("count", part.Count);
                if (part.First is not null) writer.WriteString("first", part.First);
                writer.WriteString("kind", Name(part.Kind));
                writer.WriteNumber("length", part.Length);
                writer.WriteString("path", part.Path);
                writer.WriteString("sha256", part.Sha256);
                writer.WriteEndObject();
            }

            separator = ",\n";
        }

        PackageNames.WriteAscii(destination, "\n]");
    }

    /// <exception cref="InvalidDataException">It is not a manifest.</exception>
    /// <exception cref="NotSupportedException">It is of a newer version.</exception>
    public static List<CapturePart> Read(ZipArchiveEntry entry)
    {
        try
        {
            using var stream = entry.Open();
            using var bytes = new MemoryStream();
            var buffer = new byte[1 << 14];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                bytes.Write(buffer, 0, read);
                if (bytes.Length > MostBytes) throw new InvalidDataException("The manifest is longer than a reader takes.");
            }

            bytes.Position = 0;
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.GetProperty("format").GetString() != Format) throw new InvalidDataException("The manifest is of another format.");
            var version = root.GetProperty("formatVersion").GetInt32();
            if (version > Version) throw new NotSupportedException($"This package is version {version}, and this library reads only version {Version}.");
            if (version < Version) throw new InvalidDataException("The manifest has a version that never was.");

            // Damage to a part shows in its hash, and damage here could drop a part or name it wrong without a sign.
            var list = Encoding.UTF8.GetBytes(root.GetProperty("parts").GetRawText());
            if (Hash(list, list.Length) != root.GetProperty("partsSha256").GetString())
                throw new InvalidDataException("The list of parts is not the one that was written.");

            var parts = new List<CapturePart>();
            foreach (var element in root.GetProperty("parts").EnumerateArray())
            {
                // A kind that a later writer added is not for this reader.
                if (Kind(element.GetProperty("kind").GetString()) is { } kind) parts.Add(Part(element, kind));
            }

            Check(parts);
            return parts;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The manifest is not JSON.", exception);
        }
    }

    private static CapturePart Part(JsonElement element, CapturePartKind kind) => new()
    {
        Kind = kind,
        Path = Text(element, "path")!,
        Class = kind == CapturePartKind.Table ? Text(element, "class") : null,
        First = kind == CapturePartKind.Geometry ? Text(element, "first") : null,
        Count = element.TryGetProperty("count", out var count) ? count.GetInt32() : 0,
        Length = element.GetProperty("length").GetInt64(),
        Sha256 = Text(element, "sha256")!
    };

    private static string Text(JsonElement element, string name) =>
        element.GetProperty(name).GetString() ?? throw new InvalidDataException($"A part has a '{name}' that is null.");

    private static void Check(List<CapturePart> parts)
    {
        var classes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            if (part.Length < 0 || part.Count < 0 || (part.Class is not null && !classes.Add(part.Class)))
                throw new InvalidDataException($"The manifest describes the part '{part.Path}' in a way that cannot be.");
        }

        if (parts.Count(p => p.Kind == CapturePartKind.Nodes) > 1
            || new[] { CapturePartKind.Envelope, CapturePartKind.Objects }.Any(kind => parts.Count(p => p.Kind == kind && p.Length <= MostWholeBytes) != 1))
        {
            throw new InvalidDataException("The manifest does not name the parts that every package has once.");
        }
    }

    private static string Name(CapturePartKind kind) => kind switch
    {
        CapturePartKind.Envelope => "capture",
        CapturePartKind.Objects => "objects",
        CapturePartKind.Nodes => "nodes",
        CapturePartKind.Table => "table",
        _ => "geometry"
    };

    private static CapturePartKind? Kind(string? name)
    {
        foreach (CapturePartKind kind in Enum.GetValues(typeof(CapturePartKind)))
        {
            if (Name(kind) == name) return kind;
        }

        return null;
    }
}

internal abstract class ReadOnlyStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// Takes everything and keeps nothing. Unlike <see cref="Stream.Null"/> it knows how much came, which the ZIP classes of
/// .NET Framework ask also of a stream that cannot seek.
/// </summary>
internal sealed class Nowhere : Stream
{
    private long _written;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => _written;
        set => throw new NotSupportedException();
    }

    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => _written += count;
}
