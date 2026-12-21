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
/// That needs version 2 in the line layout, where every row and shape is one line. Any other file (zipped, indented,
/// version 1) is first written as that to a temporary file, which goes away with this.
/// </remarks>
public sealed class CaptureFileSource : ICaptureSource, IDisposable
{
    private readonly Dictionary<string, Place> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Place> _shapes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _classes = new(StringComparer.Ordinal);
    private readonly FileStream _file;
    private readonly string? _temporary;
    private CaptureDeclarations _declarations = CaptureDeclarations.Empty;
    private byte[] _buffer = new byte[1 << 16];

    private CaptureFileSource(FileStream file, string? temporary)
    {
        _file = file;
        _temporary = temporary;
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
    public static CaptureFileSource Open(string path, string? directory = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A source path is required.", nameof(path));

        if (IsLines(path))
        {
            var source = new CaptureFileSource(OpenRead(path), null);
            try
            {
                if (source.Scan()) return source;
            }
            catch (JsonException exception) when (exception is not RefusedTextException)
            {
                // Not the line layout as sRvt writes it, though it starts like it: written again below, which reads
                // any capture as the other readers do and refuses a broken one in their words.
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

    public Node? Node(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        return _nodes.TryGetValue(key, out var place)
            ? _declarations.ReadNode(key, Read(place), _classes.TryGetValue(key, out var type) ? type : null)
            : null;
    }

    public GeometryBlob? Shape(string hash)
    {
        if (hash is null) throw new ArgumentNullException(nameof(hash));
        return _shapes.TryGetValue(hash, out var place) ? _declarations.ReadShape(hash, Read(place)) : null;
    }

    public IEnumerable<string> Keys() => _nodes.Keys;

    public void Dispose()
    {
        _file.Dispose();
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

    private string Read(Place place)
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

        return Utf8.GetString(_buffer, 0, place.Length);
    }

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
        var lines = new LineReader(CaptureLimits.Checked(_file));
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
                    if (!tables.Add(table)) throw new JsonException($"The table '{table}' is named twice.");
                    section = Section.Table;
                    break;
            }
        }

        if (section != Section.Top || depth != 0) throw new JsonException("The capture file ends before its last section does.");

        var text = Utf8.GetString(skeleton.GetBuffer(), 0, (int)skeleton.Length);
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
        if (places.ContainsKey(key) || (places == _nodes && _nodes.ContainsKey(key)))
            throw new JsonException($"The key '{key}' is in two places; a key is in one place only.");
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
    /// The lines of a stream, without their LF, in a buffer that is reused. A line longer than
    /// <see cref="CaptureLimits.MaxEntryBytes"/> is refused before it is held.
    /// </summary>
    private sealed class LineReader(Stream stream)
    {
        private readonly byte[] _read = new byte[1 << 20];
        private byte[] _line = new byte[1 << 16];
        private int _at;
        private int _end;
        private long _lineStart;

        public bool Next(out byte[] line, out int length)
        {
            length = 0;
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
                if ((long)length + take > CaptureLimits.MaxEntryBytes)
                {
                    throw new RefusedTextException(
                        $"A line of the capture is longer than {CaptureLimits.MaxEntryBytes >> 20} MiB at byte {_lineStart}, the most a reader takes (docs/FORMAT.md, \"Limits\").");
                }

                if (_line.Length < length + take) Array.Resize(ref _line, (int)Math.Min(Math.Max(length + take, (long)_line.Length * 2), CaptureLimits.MaxEntryBytes));
                Buffer.BlockCopy(_read, _at, _line, length, take);
                length += take;
                _at += take;
                if (stop >= 0)
                {
                    _at++;
                    _lineStart += length + 1;
                    line = _line;
                    return true;
                }
            }
        }
    }
}
