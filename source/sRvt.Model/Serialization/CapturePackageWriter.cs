// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace sRvt.Serialization;

/// <summary>
/// Takes the text of a version 2 project capture in the line layout and writes it as a package
/// (docs/FORMAT.md, "Packages"): a ZIP with a part for each class, the shapes in parts of their own, and an index.
/// </summary>
/// <remarks>
/// <para>
/// A stream, so that every writer of the line layout writes a package without knowing it. Lines go to their part as
/// they come; only the envelope and the index are held, some 100 bytes a node.
/// </para>
/// <para>
/// <b>The hash of a node</b> is of its expanded form, so each row is decoded again. That runs on other threads, a
/// batch of rows at a time, while the caller goes on.
/// </para>
/// <para>Nothing is a package until <see cref="Finish"/>: the manifest is written last.</para>
/// </remarks>
internal sealed class CapturePackageWriter : Stream
{
    /// <summary>
    /// A part of shapes is closed at the first shape that ends past this, so that reading one shape unpacks little.
    /// </summary>
    internal const int GeometryPartBytes = 4 << 20;

    private const int BatchBytes = 1 << 20;

    /// <summary>The earliest time a ZIP can hold: the time of writing would make equal captures differ.</summary>
    private static readonly DateTimeOffset NoTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly int MostBatches = Math.Max(2, Environment.ProcessorCount);

    private readonly ZipArchive _zip;
    private readonly MemoryStream _envelope = new();
    private readonly List<CapturePart> _parts = new();
    private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly MemoryStream _index = new();
    private readonly Queue<Task<Batch>> _hashing = new();
    private readonly ConcurrentBag<Batch> _spare = new();

    private byte[] _line = new byte[1 << 16];
    private int _length;

    private Section _section = Section.Top;
    private int _depth;
    private string _name = "";
    private string? _class;

    private int _declarationsStart = -1;
    private int _declarationsEnd = -1;
    private Declarations? _declarations;

    private Part? _part;
    private Batch? _batch;
    private string? _indexClass;
    private bool _indexHasRow;
    private bool _versionSeen;
    private bool _finished;

    /// <param name="destination">Gets the package. Left open.</param>
    public CapturePackageWriter(Stream destination) => _zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);

    private enum Section { Top, Nodes, Geometry, Tables, Table }

    public override void Write(byte[] buffer, int offset, int count)
    {
        var end = offset + count;
        while (offset < end)
        {
            var stop = Array.IndexOf(buffer, (byte)'\n', offset, end - offset);
            var take = (stop < 0 ? end : stop) - offset;
            if (_line.Length - _length < take) Array.Resize(ref _line, (int)Math.Min(Math.Max((long)_length + take, _line.Length * 2L), int.MaxValue - 64));
            Buffer.BlockCopy(buffer, offset, _line, _length, take);
            _length += take;
            offset += take;
            if (stop < 0) return;

            offset++;
            Line();
            _length = 0;
        }
    }

    /// <summary>Writes the envelope, the index and the manifest. The text must have ended.</summary>
    /// <exception cref="JsonException">The text was not a version 2 project capture in the line layout.</exception>
    public void Finish()
    {
        if (_length > 0 || _section != Section.Top || _depth != 0 || !_versionSeen) throw NotLines();

        Submit();
        while (_hashing.Count > 0) Collect();

        Whole(PackageNames.Envelope, CapturePartKind.Envelope, _envelope);
        EndIndex();
        Whole(PackageNames.Objects, CapturePartKind.Objects, _index);

        var entry = _zip.CreateEntry(PackageNames.Manifest, CompressionLevel.Optimal);
        entry.LastWriteTime = NoTime;
        using (var stream = entry.Open())
            CapturePackageManifest.Write(stream, _parts);
        _finished = true;
    }

    /// <summary>The index as it was written, for a check of another.</summary>
    internal byte[] Index => _finished ? _index.ToArray() : throw new InvalidOperationException("The package is not finished.");

    private void Line()
    {
        var closes = IsClose(_line, _length);
        switch (_section)
        {
            case Section.Top:
                Top(closes);
                break;
            case Section.Table when closes:
                ClosePart();
                _section = Section.Tables;
                break;
            case Section.Nodes or Section.Geometry or Section.Tables when closes:
                ClosePart();
                _section = Section.Top;
                // The place where the parts go when the text is put together again.
                Keep(Encoding.UTF8.GetBytes("\"" + _name + "\":{}" + (_length == 2 ? ",\n" : "\n")));
                break;
            case Section.Tables:
                if (_length == 0 || _line[_length - 1] != (byte)'{') throw NotLines();
                _class = Key(out var classColon);
                if (classColon != _length - 2) throw NotLines();
                _section = Section.Table;
                break;
            default:
                Row();
                break;
        }
    }

    private void Top(bool closes)
    {
        if (_depth == 1 && Is("\"geometry\":{")) (_section, _name) = (Section.Geometry, CaptureEntryReader.GeometryName);
        else if (_depth == 1 && Is("\"nodes\":{")) (_section, _name) = (Section.Nodes, CaptureEntryReader.NodesName);
        else if (_depth == 1 && Is("\"tables\":{")) (_section, _name) = (Section.Tables, CaptureCodec.TablesName);
        if (_section != Section.Top) return;

        const string declarations = "\"declarations\":";
        if (_depth == 0 && !Is("{")) throw NotLines();
        if (_depth == 1)
        {
            if (StartsWith(declarations)) _declarationsStart = (int)_envelope.Length + declarations.Length;
            if (Is("\"schemaVersion\":2") || Is("\"schemaVersion\":2,")) _versionSeen = true;
        }

        if (closes) _depth--;
        else if (_length > 0 && _line[_length - 1] is (byte)'{' or (byte)'[') _depth++;

        if (_declarationsStart >= 0 && _declarationsEnd < 0 && _depth == 1)
            _declarationsEnd = (int)_envelope.Length + (_line[_length - 1] == (byte)',' ? _length - 1 : _length);
        _envelope.Write(_line, 0, _length);
        _envelope.WriteByte((byte)'\n');
    }

    private void Row()
    {
        var key = Key(out var colon);
        var end = _line[_length - 1] == (byte)',' ? _length - 1 : _length;
        var start = colon + 1;
        if (end <= start) throw NotLines();

        if (_section == Section.Geometry && _part is { Length: >= GeometryPartBytes }) ClosePart();
        _part ??= Open(key);
        if (_section == Section.Geometry)
        {
            if (_part.LastKey is { } last && string.CompareOrdinal(last, key) >= 0) throw new JsonException("The shapes are not in the order of their keys.");
            _part.LastKey = key;
        }

        var offset = _part.Row(_line, end) + start;
        if (_section == Section.Geometry) return; // its key is its hash, and the manifest says which part has it

        var batch = _batch ??= _spare.TryTake(out var spare) ? spare : new Batch();
        batch.Add(_line, colon, start, end - start, _section == Section.Table ? _class : null, offset);
        if (batch.Length >= BatchBytes) Submit();
    }

    private void Submit()
    {
        if (_batch is not { } batch) return;
        _batch = null;
        var declarations = _declarations ??= ReadDeclarations();
        _hashing.Enqueue(Task.Run(() =>
        {
            batch.Hash(declarations);
            return batch;
        }));
        while (_hashing.Count > MostBatches) Collect();
    }

    private Declarations ReadDeclarations()
    {
        if (_declarationsEnd < 0) throw NotLines();
        using var text = new MemoryStream(_envelope.GetBuffer(), _declarationsStart, _declarationsEnd - _declarationsStart, writable: false);
        using var document = JsonDocument.Parse(text);
        return Declarations.Read(document.RootElement, null);
    }

    /// <summary>Puts the rows of the oldest batch in the index once they are hashed.</summary>
    private void Collect()
    {
        var batch = _hashing.Dequeue().GetAwaiter().GetResult();
        foreach (var row in batch.Rows)
        {
            if (_index.Length == 0) Text(_index, "{\n\"nodes\":{");
            if (row.Class != _indexClass)
            {
                if (_indexClass is null) Text(_index, _indexHasRow ? "\n},\n\"tables\":{\n" : "},\n\"tables\":{\n");
                else Text(_index, "\n},\n");
                PackageNames.WriteQuoted(_index, row.Class!);
                Text(_index, ":{");
                _indexClass = row.Class;
                _indexHasRow = false;
            }

            Text(_index, _indexHasRow ? ",\n" : "\n");
            _index.Write(batch.Bytes, row.KeyStart, row.KeyLength);
            Text(_index, string.Format(CultureInfo.InvariantCulture, ":[\"{0}\",{1},{2}]", row.Hash, row.Offset, row.Length));
            _indexHasRow = true;
        }

        batch.Clear();
        _spare.Add(batch);
    }

    private void EndIndex()
    {
        if (_index.Length == 0) Text(_index, "{\n\"nodes\":{");
        if (_indexClass is null) Text(_index, _indexHasRow ? "\n},\n\"tables\":{}\n}\n" : "},\n\"tables\":{}\n}\n");
        else Text(_index, "\n}\n}\n}\n");
    }

    private Part Open(string key)
    {
        var (kind, path) = _section switch
        {
            Section.Nodes => (CapturePartKind.Nodes, PackageNames.Nodes),
            Section.Geometry => (CapturePartKind.Geometry, PackageNames.Geometry(_parts)),
            _ => (CapturePartKind.Table, PackageNames.Table(_class!, _paths))
        };
        return new Part(this, path, kind, _section == Section.Table ? _class : null, _section == Section.Geometry ? key : null);
    }

    private void ClosePart()
    {
        if (_part is null) return;
        _parts.Add(_part.Close());
        _part = null;
    }

    private void Whole(string path, CapturePartKind kind, MemoryStream content)
    {
        var part = new Part(this, path, kind, null, null);
        part.Raw(content.GetBuffer(), (int)content.Length);
        _parts.Add(part.Close());
    }

    private void Keep(byte[] line) => _envelope.Write(line, 0, line.Length);

    private static void Text(Stream stream, string ascii)
    {
        foreach (var c in ascii) stream.WriteByte((byte)c);
    }

    /// <summary>The key the line starts with, and where the colon after it is.</summary>
    private string Key(out int colon)
    {
        var i = 1;
        while (i < _length && _line[i] != (byte)'"') i += _line[i] == (byte)'\\' ? 2 : 1;
        if (_length == 0 || _line[0] != (byte)'"' || i + 1 >= _length || _line[i + 1] != (byte)':') throw NotLines();
        colon = i + 1;
        return PackageNames.Unquote(_line, 0, i + 1);
    }

    private static bool IsClose(byte[] line, int length) =>
        length is 1 or 2 && line[0] is (byte)'}' or (byte)']' && (length == 1 || line[1] == (byte)',');

    private bool Is(string text) => _length == text.Length && StartsWith(text);

    private bool StartsWith(string text)
    {
        if (_length < text.Length) return false;
        for (var i = 0; i < text.Length; i++)
        {
            if (_line[i] != (byte)text[i]) return false;
        }

        return true;
    }

    private static JsonException NotLines() => new("A package is made from a version 2 project capture in the line layout, and this text is not one.");

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // After a failure: no task may be left running, and what it threw is not the news any more.
            while (_hashing.Count > 0)
            {
                try
                {
                    _hashing.Dequeue().Wait();
                }
                catch (AggregateException)
                {
                }
            }

            _part?.Abandon();
            _part = null;
            _zip.Dispose();
        }

        base.Dispose(disposing);
    }

    public override void Flush() { }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>One part while it is written: a JSON object with a row on each line.</summary>
    private sealed class Part
    {
        private readonly CapturePart _description;
        private readonly Stream _stream;
        private readonly IncrementalHash _sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] _buffer = new byte[1 << 16];
        private int _used;

        public Part(CapturePackageWriter owner, string path, CapturePartKind kind, string? type, string? first)
        {
            _description = new CapturePart { Path = path, Kind = kind, Class = type, First = first };
            var entry = owner._zip.CreateEntry(path, CompressionLevel.Optimal);
            entry.LastWriteTime = NoTime;
            _stream = entry.Open();
        }

        public long Length { get; private set; }

        public string? LastKey { get; set; }

        /// <summary>Adds the first <paramref name="length"/> bytes of a line as a row; where they start in the part.</summary>
        public long Row(byte[] line, int length)
        {
            Byte(_description.Count == 0 ? (byte)'{' : (byte)',');
            Byte((byte)'\n');
            var at = Length;
            Raw(line, length);
            _description.Count++;
            return at;
        }

        public void Raw(byte[] bytes, int length)
        {
            Length += length;
            if (length > _buffer.Length - _used) Drain();
            if (length > _buffer.Length)
            {
                Send(bytes, length);
                return;
            }

            Buffer.BlockCopy(bytes, 0, _buffer, _used, length);
            _used += length;
        }

        public CapturePart Close()
        {
            if (_description.Count > 0)
            {
                Byte((byte)'\n');
                Byte((byte)'}');
                Byte((byte)'\n');
            }

            Drain();
            _stream.Dispose();
            _description.Length = Length;
            _description.Sha256 = PackageNames.Hex(_sha.GetHashAndReset(), 32);
            _sha.Dispose();
            return _description;
        }

        public void Abandon()
        {
            _stream.Dispose();
            _sha.Dispose();
        }

        private void Byte(byte value)
        {
            if (_used == _buffer.Length) Drain();
            _buffer[_used++] = value;
            Length++;
        }

        private void Drain()
        {
            Send(_buffer, _used);
            _used = 0;
        }

        private void Send(byte[] bytes, int length)
        {
            _sha.AppendData(bytes, 0, length);
            _stream.Write(bytes, 0, length);
        }
    }

    private struct BatchRow
    {
        public string? Class;
        public int KeyStart;
        public int KeyLength;
        public int ValueStart;
        public int Length;
        public long Offset;
        public string Hash;
    }

    /// <summary>Rows copied out of the text, to be hashed on another thread.</summary>
    private sealed class Batch
    {
        private readonly MemoryStream _bytes = new();
        private readonly List<BatchRow> _rows = new();
        private NodeHasher? _hasher;

        public long Length => _bytes.Length;

        public byte[] Bytes => _bytes.GetBuffer();

        public IReadOnlyList<BatchRow> Rows => _rows;

        public void Add(byte[] line, int keyLength, int valueStart, int valueLength, string? type, long offset)
        {
            var row = new BatchRow { Class = type, KeyStart = (int)_bytes.Length, KeyLength = keyLength, Length = valueLength, Offset = offset, Hash = "" };
            _bytes.Write(line, 0, keyLength);
            row.ValueStart = (int)_bytes.Length;
            _bytes.Write(line, valueStart, valueLength);
            _rows.Add(row);
        }

        public void Hash(Declarations declarations)
        {
            _hasher ??= new NodeHasher(declarations);
            for (var i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                row.Hash = _hasher.Hash(Bytes, row.ValueStart, row.Length, row.Class);
                _rows[i] = row;
            }
        }

        public void Clear()
        {
            _bytes.SetLength(0);
            _rows.Clear();
        }
    }
}

/// <summary>
/// The content hash of a node: the first 32 hexadecimal digits of the SHA-256 of <c>srvt-node-1</c>, a line feed, and
/// the node in its expanded form with its class, as compact JSON with sorted keys. The declarations of the file have no
/// part in it, so the same node has the same hash in any capture.
/// </summary>
/// <remarks>Not safe for use by several threads at once.</remarks>
internal sealed class NodeHasher(Declarations declarations)
{
    private static readonly byte[] Prefix = Encoding.ASCII.GetBytes("srvt-node-1\n");
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = CanonicalJson.Options.DeserializeOptions.MaxDepth };

    private readonly DeclaredValueDecoder _decoder = new(declarations, null);
    private readonly MemoryStream _output = new();
    private readonly IncrementalHash _sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    public string Hash(byte[] json, int offset, int count, string? tableClass)
    {
        using var row = Parse(json, offset, count);
        _output.SetLength(0);
        using (var writer = new Utf8JsonWriter(_output, CaptureCodec.WriterOptions))
            _decoder.Node(writer, row.RootElement, "node", tableClass);

        using var expanded = Parse(_output.ToArray(), 0, (int)_output.Length);
        _output.SetLength(0);
        using (var writer = new Utf8JsonWriter(_output, CaptureCodec.WriterOptions))
            CanonicalJsonStreamWriter.WriteSorted(writer, expanded.RootElement);

        _sha.AppendData(Prefix);
        _sha.AppendData(_output.GetBuffer(), 0, (int)_output.Length);
        return PackageNames.Hex(_sha.GetHashAndReset(), 16);
    }

    private static JsonDocument Parse(byte[] json, int offset, int count)
    {
        // The Stream overload: the byte[] one needs System.Memory on .NET Framework.
        using var stream = new MemoryStream(json, offset, count, writable: false);
        return JsonDocument.Parse(stream, Options);
    }
}
