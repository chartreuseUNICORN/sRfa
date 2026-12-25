// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace sRvt.Serialization;

/// <summary>
/// A capture file read for <see cref="CaptureFetch"/> without loading it: one pass records where each node and shape
/// line is, and then only the lines asked for are read and decoded (docs/SCHEMA-V2-RELATIONAL.md, "Library shape").
/// </summary>
/// <remarks>
/// That needs version 2 in the line layout, where every row and shape is one line. Of a package
/// (<see cref="CapturePackage"/>) the index is read, and a part is unpacked to a temporary file when something in it is
/// first asked for, and never checked before that. Any other file (zipped as one, indented, version 1) is first written
/// in the line layout to a temporary file. Temporary files go away with this.
/// </remarks>
public sealed class CaptureFileSource : ICaptureSource, IDisposable
{
    private readonly Dictionary<string, Place> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Place> _shapes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _classes = new(StringComparer.Ordinal);
    private readonly FileStream _file;
    private readonly string? _temporary;

    /// <summary>For a package, whose unpacked parts are in <see cref="_file"/>.</summary>
    private readonly CapturePackage? _package;

    /// <summary>Where each part that was unpacked starts in <see cref="_file"/>.</summary>
    private readonly Dictionary<CapturePart, long> _unpacked = new();

    private IReadOnlyDictionary<string, CaptureObject> _objects = new Dictionary<string, CaptureObject>();
    private CaptureDeclarations _declarations = CaptureDeclarations.Empty;
    private byte[] _buffer = new byte[1 << 16];

    private CaptureFileSource(FileStream file, string? temporary, CapturePackage? package = null)
    {
        _file = file;
        _temporary = temporary;
        _package = package;
        Envelope = new DocumentCapture();
    }

    public DocumentCapture Envelope { get; private set; }

    /// <summary>Whether the file had to be written again first, because it was not version 2 in the line layout.</summary>
    public bool Converted => _temporary is not null;

    /// <summary>Open a capture file of any version and layout, zipped or not.</summary>
    /// <param name="path">The file.</param>
    /// <param name="directory">Where a temporary copy goes, if one is needed. Null: the user's temporary folder.</param>
    /// <exception cref="JsonException">It is not a capture this library reads, or a key is in two places.</exception>
    /// <exception cref="NotSupportedException">As <see cref="DocumentCaptureFile.Read"/>.</exception>
    /// <exception cref="IOException">As <see cref="CanonicalJson.ReadText"/>.</exception>
    public static CaptureFileSource Open(string path, string? directory = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A source path is required.", nameof(path));

        if (File.Exists(path) && CapturePackage.IsPackage(path) && OpenPackage(path, directory) is { } packaged) return packaged;

        if (IsLines(path))
        {
            var source = new CaptureFileSource(OpenRead(path), null);
            try
            {
                if (source.Scan()) return source;
            }
            catch (Exception exception) when (exception is NotLinesException || (exception is JsonException and not JsonTextRefusedException))
            {
                // Not the line layout as sRvt writes it, though it starts like it: written again below, which reads
                // any capture as the other readers do and refuses a broken one in their words. A refusal of the text,
                // which every reader makes in the same words, and a fault of the file are not this, and go up.
            }
            catch
            {
                source.Dispose();
                throw;
            }

            source.Dispose();
        }

        var temporary = Path.Combine(directory ?? Path.GetTempPath(), "sRvt-" + Guid.NewGuid().ToString("N") + ".project.json");
        CaptureFileSource? converted = null;
        try
        {
            DocumentCaptureFile.SaveFile(path, temporary);
            converted = new CaptureFileSource(OpenRead(temporary), temporary);
            if (!converted.Scan()) throw new JsonException("The capture, written again as version 2, is not in the line layout.");
            return converted;
        }
        catch
        {
            if (converted is not null) converted.Dispose();
            else File.Delete(temporary);
            throw;
        }
    }

    /// <summary>Null when the text of the package is not version 2; it is then read as any other file.</summary>
    private static CaptureFileSource? OpenPackage(string path, string? directory)
    {
        var package = CapturePackage.Open(path);
        CaptureFileSource? source = null;
        try
        {
            var unpacked = new FileStream(Path.Combine(directory ?? Path.GetTempPath(), "sRvt-" + Guid.NewGuid().ToString("N") + ".parts"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose | FileOptions.RandomAccess);
            source = new CaptureFileSource(unpacked, null, package);
            string text;
            try
            {
                text = Utf8.GetString(package.Whole(CapturePartKind.Envelope));
            }
            catch (Exception exception) when (CapturePackage.IsDamage(exception))
            {
                throw CapturePackage.Corrupt(path, exception);
            }

            if (source.ReadEnvelope(text))
            {
                source._objects = package.ReadObjects();
                return source;
            }

            source.Dispose();
            return null;
        }
        catch
        {
            if (source is not null) source.Dispose();
            else package.Dispose();
            throw;
        }
    }

    public Node? Node(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        if (_package is not null)
            return _objects.TryGetValue(key, out var found) ? _declarations.ReadNode(key, Read(key, found), found.Part.Class) : null;

        return _nodes.TryGetValue(key, out var place)
            ? _declarations.ReadNode(key, Read(place), _classes.TryGetValue(key, out var type) ? type : null)
            : null;
    }

    public GeometryBlob? Shape(string hash)
    {
        if (hash is null) throw new ArgumentNullException(nameof(hash));
        if (_package is not null && GeometryPart(hash) is { } part) Unpack(part);
        return _shapes.TryGetValue(hash, out var place) ? _declarations.ReadShape(hash, Read(place)) : null;
    }

    public IEnumerable<string> Keys() => _package is null ? _nodes.Keys : _objects.Keys;

    /// <summary>
    /// The hash of what the node of <paramref name="key"/> says, or null when there is none. The same in any two
    /// captures whose nodes have the same content (docs/FORMAT.md, "Packages"). From a package it is read from the
    /// index, without unpacking the node; from any other file it is worked out from the node.
    /// </summary>
    public string? ContentHash(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        if (_package is not null) return _objects.TryGetValue(key, out var found) ? found.Hash : null;
        if (!_nodes.TryGetValue(key, out var place)) return null;

        var text = Utf8.GetBytes(Read(place));
        return _declarations.HashNode(text, _classes.TryGetValue(key, out var type) ? type : null);
    }

    /// <summary>The part that has the shape if any has: the parts are in key order, and each names its first key.</summary>
    private CapturePart? GeometryPart(string hash)
    {
        CapturePart? last = null;
        foreach (var part in _package!.Parts)
        {
            if (part.Kind != CapturePartKind.Geometry) continue;
            if (string.CompareOrdinal(part.First, hash) > 0) break;
            last = part;
        }

        return last;
    }

    /// <summary>The text of a node of a package, once its line is seen to be that node's.</summary>
    private string Read(string key, CaptureObject found)
    {
        using var quoted = new MemoryStream();
        PackageNames.WriteQuoted(quoted, key);
        quoted.WriteByte((byte)':');
        var head = Utf8.GetString(quoted.GetBuffer(), 0, (int)quoted.Length);
        var start = found.Offset - quoted.Length;
        if (start < 0) throw WrongPlace();

        // The value is checked as one of JSON on its own, so the key before it is read apart.
        var part = Unpack(found.Part);
        if (Bytes(new Place { Offset = part + start, Length = (int)quoted.Length }) != head) throw WrongPlace();
        return Read(new Place { Offset = part + found.Offset, Length = found.Length });

        JsonException WrongPlace() => new($"The index of the package gives a wrong place for '{key}'.");
    }

    /// <summary>Unpacks a part, once, and where it starts. The places of its shapes are recorded.</summary>
    private long Unpack(CapturePart part)
    {
        if (_unpacked.TryGetValue(part, out var start)) return start;

        start = _file.Length;
        _file.Position = start;
        try
        {
            using var stream = _package!.OpenPart(part);
            stream.CopyTo(_file, 1 << 16);
            _file.Flush();
        }
        catch (InvalidDataException exception)
        {
            throw new IOException($"The package is truncated or corrupt: {exception.Message}", exception);
        }

        if (part.Kind == CapturePartKind.Geometry)
        {
            _file.Position = start;
            var lines = new LineReader(_file);
            var offset = start;
            while (lines.Next(out var line, out var length))
            {
                if (length > 0 && line[0] == (byte)'"') Entry(_shapes, null, line, length, offset);
                offset += length + 1;
            }
        }

        _unpacked.Add(part, start);
        return start;
    }

    public void Dispose()
    {
        _file.Dispose();
        _package?.Dispose();
        if (_temporary is not null)
        {
            try
            {
                File.Delete(_temporary);
            }
            catch (IOException)
            {
                // Best effort: it is in a temporary folder.
            }
        }
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);

    /// <summary>Not zipped, an object on its first line and a member without indent on the next, as sRvt writes the line layout.</summary>
    private static bool IsLines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var head = new byte[3];
        var read = stream.Read(head, 0, 3);
        return read == 3 && head[0] == (byte)'{' && head[1] == (byte)'\n' && head[2] == (byte)'"';
    }

    /// <summary>
    /// The text of an entry, checked again as one value (<see cref="CaptureLimits"/>): its bytes were checked by the scan,
    /// but they are read again from the file, which may have changed since.
    /// </summary>
    private string Read(Place place)
    {
        Fill(place);
        var check = JsonTextCheck.Value();
        check.Feed(_buffer, 0, place.Length);
        check.End();
        return Utf8.GetString(_buffer, 0, place.Length);
    }

    private string Bytes(Place place)
    {
        Fill(place);
        return Encoding.UTF8.GetString(_buffer, 0, place.Length);
    }

    private void Fill(Place place)
    {
        if (_buffer.Length < place.Length) _buffer = new byte[Math.Max(place.Length, _buffer.Length * 2)];
        _file.Position = place.Offset;
        var done = 0;
        while (done < place.Length)
        {
            var n = _file.Read(_buffer, done, place.Length - done);
            if (n == 0) throw new EndOfStreamException("The capture file changed while it was read.");
            done += n;
        }
    }

    /// <summary>The file is not the line layout as this library writes it, though it starts like it; it is written again first.</summary>
    private sealed class NotLinesException : Exception;

    private static readonly UTF8Encoding Utf8 = new(false, true);

    private enum Section { Top, Nodes, Geometry, Tables, Table }

    /// <summary>
    /// One pass: the place of each row, node and shape, and the rest of the file, which is small, kept as text to be
    /// read as the envelope. False when the file is not version 2.
    /// </summary>
    private bool Scan()
    {
        using var skeleton = new MemoryStream();
        var section = Section.Top;
        string? table = null;
        var depth = 0;
        long offset = 0;
        var tables = new HashSet<string>(StringComparer.Ordinal);
        // Disposed on every way out, so no read ahead in the file is left running when the file is read again or closed.
        using var checkedFile = CaptureLimits.Checked(_file, leaveOpen: true);
        var lines = new LineReader(checkedFile);
        while (lines.Next(out var line, out var length))
        {
            var start = offset;
            offset += length + 1;
            var closes = IsClose(line, length);
            switch (section)
            {
                case Section.Top:
                    Keep(skeleton, line, length);
                    if (depth == 1 && Is(line, length, "\"tables\":{")) section = Section.Tables;
                    else if (depth == 1 && Is(line, length, "\"nodes\":{")) section = Section.Nodes;
                    else if (depth == 1 && Is(line, length, "\"geometry\":{")) section = Section.Geometry;
                    else if (closes) depth--;
                    else if (length > 0 && line[length - 1] is (byte)'{' or (byte)'[') depth++;
                    break;
                case Section.Nodes or Section.Geometry or Section.Table when closes:
                    if (section == Section.Table)
                    {
                        section = Section.Tables;
                    }
                    else
                    {
                        Keep(skeleton, line, length);
                        section = Section.Top;
                    }

                    break;
                case Section.Nodes or Section.Geometry or Section.Table:
                    Entry(section == Section.Geometry ? _shapes : _nodes, table, line, length, start);
                    break;
                case Section.Tables when closes:
                    Keep(skeleton, line, length);
                    section = Section.Top;
                    break;
                case Section.Tables:
                    if (length == 0 || line[length - 1] != (byte)'{')
                        throw new JsonException($"A line of tables at byte {start} is not the start of a table.");
                    table = Key(line, length, out _);
                    if (!tables.Add(table)) throw new JsonTextRefusedException($"The table '{table}' is named twice.");
                    section = Section.Table;
                    break;
            }
        }

        if (section != Section.Top || depth != 0) throw new JsonException("The capture file ends before its last section does.");

        return ReadEnvelope(Utf8.GetString(skeleton.GetBuffer(), 0, (int)skeleton.Length));
    }

    /// <summary>The rest of the file, without its nodes and shapes. False when it is not version 2.</summary>
    private bool ReadEnvelope(string text)
    {
        using (var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = CanonicalJson.Options.DeserializeOptions.MaxDepth }))
        {
            if (!document.RootElement.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var number) || number != CaptureCodec.Version)
            {
                return false;
            }

            if (document.RootElement.TryGetProperty("declarations", out var declarations))
                _declarations = CaptureDeclarations.Parse(declarations.GetRawText());
        }

        Envelope = DocumentCaptureFile.Parse(text);

        // Every node and shape is on a line of its own in its section, which the envelope leaves out; any left in it
        // were written another way, and the file is read as any other is.
        return Envelope.Nodes is not { Count: > 0 } && Envelope.Geometry is not { Count: > 0 };
    }

    private void Entry(Dictionary<string, Place> places, string? table, byte[] line, int length, long start)
    {
        var key = Key(line, length, out var colon);
        var end = length;
        if (end > 0 && line[end - 1] == (byte)',') end--;
        var place = new Place { Offset = start + colon + 1, Length = end - colon - 1 };
        // The checks of the text refuse a key given twice before its line comes here; this is their backstop.
        if (places.ContainsKey(key))
            throw new JsonTextRefusedException($"The key '{key}' is in two places; a key is in one place only.");
        places.Add(key, place);
        if (places == _nodes && table is not null) _classes.Add(key, table);
    }

    /// <summary>The JSON string a line starts with, and where the colon after it is.</summary>
    private static string Key(byte[] line, int length, out int colon)
    {
        if (length == 0 || line[0] != (byte)'"') throw new JsonException("A line of a table does not start with a key.");
        var i = 1;
        while (i < length && line[i] != (byte)'"') i += line[i] == (byte)'\\' ? 2 : 1;
        if (i + 1 >= length || line[i + 1] != (byte)':') throw new JsonException("A line of a table does not start with a key.");
        colon = i + 1;
        return JsonSerializer.Deserialize<string>(Utf8.GetString(line, 0, i + 1)) ?? throw new JsonException("A key is null.");
    }

    private static bool IsClose(byte[] line, int length)
    {
        if (length > 0 && line[length - 1] == (byte)',') length--;
        return length == 1 && line[0] is (byte)'}' or (byte)']';
    }

    private static bool Is(byte[] line, int length, string text)
    {
        if (length != text.Length) return false;
        for (var i = 0; i < length; i++)
        {
            if (line[i] != (byte)text[i]) return false;
        }

        return true;
    }

    private static void Keep(Stream skeleton, byte[] line, int length)
    {
        skeleton.Write(line, 0, length);
        skeleton.WriteByte((byte)'\n');
    }

    private struct Place
    {
        public long Offset;
        public int Length;
    }

    /// <summary>
    /// The lines of a stream, without their LF, in a buffer that is reused. A line of the line layout is a key, a colon,
    /// a value of at most <see cref="CaptureLimits.MaxEntryBytes"/> (the limit of an entry, which counts its value) and
    /// a comma; a longer line is not of the line layout, and the file is written again instead (<see cref="NotLinesException"/>).
    /// </summary>
    /// <remarks>
    /// The stream is checked (<see cref="CaptureLimits.Checked"/>), which refuses a key longer than
    /// <see cref="CaptureLimits.MaxStringBytes"/>, at most six times that as written, so a line held here is at most
    /// <see cref="LongestLine"/>.
    /// </remarks>
    private sealed class LineReader(Stream stream)
    {
        /// <summary>A key at its longest as written, its quotes, the colon, a value at its longest and the comma.</summary>
        internal const long LongestLine = 6L * CaptureLimits.MaxStringBytes + 2 + 1 + CaptureLimits.MaxEntryBytes + 1;

        private readonly byte[] _read = new byte[1 << 20];
        private byte[] _line = new byte[1 << 16];
        private int _at;
        private int _end;

        public bool Next(out byte[] line, out int length)
        {
            length = 0;
            var valueStart = -1;
            var any = false;
            while (true)
            {
                if (_at == _end)
                {
                    _end = stream.Read(_read, 0, _read.Length);
                    _at = 0;
                    if (_end == 0)
                    {
                        line = _line;
                        return any;
                    }
                }

                any = true;
                var stop = Array.IndexOf(_read, (byte)'\n', _at, _end - _at);
                var take = (stop < 0 ? _end : stop) - _at;
                if ((long)length + take > LongestLine) throw new NotLinesException();

                if (_line.Length < length + take) Array.Resize(ref _line, (int)Math.Min(Math.Max(length + take, (long)_line.Length * 2), LongestLine));
                Buffer.BlockCopy(_read, _at, _line, length, take);
                length += take;
                _at += take;
                if (length > CaptureLimits.MaxEntryBytes)
                {
                    if (valueStart < 0) valueStart = ValueStart(_line, length);
                    if (valueStart >= 0 && length - valueStart > CaptureLimits.MaxEntryBytes + 1) throw new NotLinesException();
                }

                if (stop >= 0)
                {
                    _at++;
                    line = _line;
                    return true;
                }
            }
        }

        /// <summary>Where the value of a line that starts with a key starts; -1 while the key goes on past what is held.</summary>
        private static int ValueStart(byte[] line, int length)
        {
            if (line[0] != (byte)'"') throw new NotLinesException();
            var i = 1;
            while (i < length && line[i] != (byte)'"') i += line[i] == (byte)'\\' ? 2 : 1;
            if (i + 1 >= length) return -1;
            if (line[i + 1] != (byte)':') throw new NotLinesException();
            return i + 2;
        }
    }
}
