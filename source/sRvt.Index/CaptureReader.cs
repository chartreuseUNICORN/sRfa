using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt.Index;

/// <summary>
/// Reads a capture one node at a time. <see cref="DocumentCaptureFile.Read"/> holds the whole text and the
/// whole graph, which is many times the size of the file, and most of that is geometry that an index leaves out.
/// </summary>
/// <remarks>Each node and the envelope go through the readers of sRvt.Model, so they mean what they mean there.</remarks>
internal static class CaptureReader
{
    /// <summary>Lowercase hex sha256 of the capture's JSON, the same for a plain and a gzip file with the same layout.</summary>
    public static string Hash(string path)
    {
        using var content = Open(path);
        return Guard(path, () => Hex(SHA256.HashData(content)));
    }

    /// <param name="path">A plain or gzip capture.</param>
    /// <param name="onNode">Called for every node, in the order of the file, with the number of bytes read until then.</param>
    /// <returns>The capture without nodes, geometry and types, and its <see cref="Hash"/>.</returns>
    /// <exception cref="JsonException">The file is not a well-formed capture.</exception>
    /// <exception cref="NotSupportedException">It is a document of another kind or version.</exception>
    /// <exception cref="IOException">It cannot be read, or is damaged gzip.</exception>
    public static (DocumentCapture Envelope, string Hash) Read(string path, Action<string, Node, long> onNode)
    {
        // The limits every reader of sRvt.Model keeps, checked as the bytes arrive, so a file is refused here as there.
        using var content = CaptureLimits.Checked(Open(path));
        return Guard(path, () => ReadContent(content, onNode));
    }

    private static Stream Open(string path) =>
        File.Exists(path) ? CanonicalJson.OpenRead(path) : throw new FileNotFoundException($"No such file: {path}", path);

    private static T Guard<T>(string path, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (InvalidDataException ex)
        {
            throw new IOException($"The gzip file is truncated or corrupt: {path}", ex);
        }
    }

    /// <summary>Half of a surrogate pair, written as an escape, is valid JSON and not valid text.</summary>
    private static T ValidText<T>(Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (InvalidOperationException ex)
        {
            throw new JsonException("The document holds a text that is not valid Unicode.", ex);
        }
    }

    private static (DocumentCapture, string) ReadContent(Stream content, Action<string, Node, long> onNode)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var json = new Tokens(content, hash);

        if (!json.Next(out var type, out _) || type != JsonTokenType.StartObject)
            throw new JsonException("The document is not a JSON object.");

        var envelope = new StringBuilder("{");
        var large = new HashSet<string>(StringComparer.Ordinal);
        CaptureDeclarations? declarations = null;
        var seen = new Seen();
        using var shapes = new ShapeCheck();
        try
        {
            ReadMembers();
        }
        catch
        {
            // A shape comes before what follows it in the file, so its problem is the one to report.
            shapes.Finish();
            throw;
        }

        shapes.Finish();
        var text = envelope.Append('}').ToString();
        return (ValidText(() => ParseEnvelope(text, declarations is not null, seen)), Hex(hash.GetHashAndReset()));

        void ReadMembers()
        {
            while (json.Next(out type, out var name) && type == JsonTokenType.PropertyName)
            {
                // A name is read as it is written; one that is a known name in another case is refused, as by every reader
                // of sRvt.Model (docs/FORMAT.md, "Limits").
                var section = name!;
                if (DocumentCaptureFile.TopLevelNameProblem(section) is { } problem)
                    throw new JsonException(problem);
                if (section is "nodes" or "geometry" or "types" or "declarations" or "tables")
                {
                    // The checks of the text refuse a name given twice first; this is what is left if they did not.
                    if (!large.Add(section))
                        throw new JsonException($"{section} appears more than once.");

                    if (section == "declarations")
                    {
                        // Sorted keys put it first, and a node read without them would mean something else.
                        if (large.Contains("nodes") || large.Contains("tables"))
                            throw new JsonException("declarations comes after the nodes; this reader needs it first, as sRvt writes it.");
                        declarations = CaptureDeclarations.Parse(json.Value());
                    }
                    else if (section == "nodes")
                        ReadNodes(json, declarations, onNode, seen);
                    else if (section == "tables")
                        ReadTables(json, declarations ?? CaptureDeclarations.Empty, onNode, seen);
                    else if (section == "geometry")
                        ReadGeometry(json, declarations, shapes);
                    else
                        json.Skip();
                    continue;
                }

                envelope.Append(envelope.Length > 1 ? "," : "").Append(JsonSerializer.Serialize(name)).Append(':').Append(json.Value());
            }

            // Anything but white space after the document is an error. This also brings the hash to the end.
            while (json.Next(out _, out _))
            {
            }
        }
    }

    /// <summary>What the version decides once it is known, which in sorted keys is after the nodes.</summary>
    private sealed class Seen
    {
        public bool Rows;
    }

    private static void ReadNodes(Tokens json, CaptureDeclarations? declarations, Action<string, Node, long> onNode, Seen seen)
    {
        if (!json.Next(out var type, out _) || type != JsonTokenType.StartObject)
            throw new JsonException($"nodes is {KindName(type)}; it must be an object.");

        while (json.Next(out type, out var key) && type == JsonTokenType.PropertyName)
        {
            Node node;
            try
            {
                // A file with declarations is version 2's encoding; one without is read as it always was.
                node = declarations is null ? CanonicalJson.Deserialize<Node>(json.Value()) : declarations.ReadNode(key!, json.Value());
            }
            catch (JsonException ex)
            {
                throw new JsonException($"nodes['{key}']: {ex.Message}", ex);
            }

            onNode(key!, node, json.BytesRead);
        }
    }

    /// <summary>
    /// Each shape is read as <see cref="DocumentCaptureFile.Read"/> reads it, and then let go: an index holds no
    /// geometry, but a file whose shapes no reader takes is no capture to index.
    /// </summary>
    private static void ReadGeometry(Tokens json, CaptureDeclarations? declarations, ShapeCheck shapes)
    {
        if (!json.Next(out var type, out _) || type != JsonTokenType.StartObject)
            throw new JsonException($"geometry is {KindName(type)}; it must be an object.");

        while (json.Next(out type, out var key) && type == JsonTokenType.PropertyName)
            shapes.Add(key!, json.Value(), declarations);
    }

    /// <summary>
    /// Reads the shapes on the thread pool, several at once and taken in the order of the file, while the nodes after
    /// them are read; the failure of the first shape in the file that fails is the failure, as if each had been read in
    /// turn. At most <see cref="Budget"/> characters of shapes wait or are being read at once, or one shape of any size
    /// when no other does.
    /// </summary>
    private sealed class ShapeCheck : IDisposable
    {
        private const long Budget = 32L << 20;

        /// <summary>The most shapes read at once.</summary>
        private static readonly int Workers = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);

        private readonly object _gate = new();
        private readonly Queue<(long Order, string Key, string Json, CaptureDeclarations? Declarations)> _waiting = new();
        private long _pendingChars;
        private int _pending;
        private int _running;
        private long _next;
        private long _failedAt = long.MaxValue;
        private System.Runtime.ExceptionServices.ExceptionDispatchInfo? _failure;

        public void Add(string key, string json, CaptureDeclarations? declarations)
        {
            lock (_gate)
            {
                while (_failure is null && _pending > 0 && _pendingChars + json.Length > Budget) Monitor.Wait(_gate);
                // A shape after one that failed cannot be the first failure; reported by Finish.
                if (_failure is not null) return;
                _waiting.Enqueue((_next++, key, json, declarations));
                _pending++;
                _pendingChars += json.Length;
                if (_running >= Workers) return;
                _running++;
            }

            Task.Run(Work);
        }

        private void Work()
        {
            while (true)
            {
                (long Order, string Key, string Json, CaptureDeclarations? Declarations) shape;
                lock (_gate)
                {
                    // Every shape still waiting comes after every shape taken, so after any that failed.
                    if (_waiting.Count == 0 || _failure is not null)
                    {
                        while (_waiting.Count > 0)
                        {
                            _pendingChars -= _waiting.Dequeue().Json.Length;
                            _pending--;
                        }

                        _running--;
                        Monitor.PulseAll(_gate);
                        return;
                    }

                    shape = _waiting.Dequeue();
                }

                System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
                try
                {
                    Read(shape.Key, shape.Json, shape.Declarations);
                }
                catch (Exception exception)
                {
                    failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
                }

                lock (_gate)
                {
                    _pending--;
                    _pendingChars -= shape.Json.Length;
                    if (failure is not null && shape.Order < _failedAt)
                    {
                        _failedAt = shape.Order;
                        _failure = failure;
                    }

                    Monitor.PulseAll(_gate);
                }
            }
        }

        /// <summary>Each shape is read as <see cref="DocumentCaptureFile.Read"/> reads it, and then let go.</summary>
        private static void Read(string key, string json, CaptureDeclarations? declarations)
        {
            try
            {
                if (declarations is null)
                    _ = CanonicalJson.Deserialize<GeometryBlob>(json);
                else
                    _ = declarations.ReadShape(key, json);
            }
            catch (JsonException ex)
            {
                var where = $"geometry['{key}']";
                throw new JsonException(ex.Message.StartsWith(where, StringComparison.Ordinal) ? ex.Message : $"{where}: {ex.Message}", ex);
            }
        }

        /// <summary>Waits for the shapes that wait, and throws the failure of the first that failed.</summary>
        public void Finish()
        {
            lock (_gate)
            {
                while (_running > 0) Monitor.Wait(_gate);
            }

            _failure?.Throw();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                while (_running > 0) Monitor.Wait(_gate);
            }
        }
    }

    /// <summary>The rows of each table, each a node of the table's class.</summary>
    private static void ReadTables(Tokens json, CaptureDeclarations declarations, Action<string, Node, long> onNode, Seen seen)
    {
        if (!json.Next(out var type, out _) || type != JsonTokenType.StartObject)
            throw new JsonException($"tables is {KindName(type)}; it must be an object.");

        var tables = new HashSet<string>(StringComparer.Ordinal);
        while (json.Next(out type, out var table) && type == JsonTokenType.PropertyName)
        {
            if (!tables.Add(table!))
                throw new JsonException($"duplicate key '{table}' in $['tables'].");
            if (!json.Next(out type, out _) || type != JsonTokenType.StartObject)
                throw new JsonException($"tables['{table}'] is {KindName(type)}; a table is an object of rows.");

            while (json.Next(out type, out var key) && type == JsonTokenType.PropertyName)
            {
                seen.Rows = true;
                Node node;
                try
                {
                    node = declarations.ReadNode(key!, json.Value(), table);
                }
                catch (JsonException ex)
                {
                    // A declared value's problem already names its place.
                    var where = $"tables['{table}']['{key}']";
                    throw new JsonException(ex.Message.StartsWith(where, StringComparison.Ordinal) ? ex.Message : $"{where}: {ex.Message}", ex);
                }

                onNode(key!, node, json.BytesRead);
            }
        }
    }

    /// <summary>The words sRvt.Model uses for a value of the wrong JSON type, so that every reader says the same.</summary>
    private static string KindName(JsonTokenType type) => type switch
    {
        JsonTokenType.StartObject => "an object",
        JsonTokenType.StartArray => "an array",
        JsonTokenType.String => "a string",
        JsonTokenType.Number => "a number",
        JsonTokenType.True or JsonTokenType.False => "a boolean",
        JsonTokenType.Null => "null",
        _ => "missing"
    };

    private static DocumentCapture ParseEnvelope(string json, bool hasDeclarations, Seen seen)
    {
        var kind = DocumentCaptureFile.DetectKind(json)
                   ?? throw new JsonException("The document has no kind, so it is not a project capture.");
        if (kind != DocumentKinds.Project)
            throw new NotSupportedException($"document kind '{kind}' is not supported; expected '{DocumentKinds.Project}'.");

        // Version 1 holds the same content without declarations, so its nodes read as they are. An older version
        // that needs more than a new number would have to be upgraded as a whole before its nodes are read; the test
        // that indexes every frozen version fails when there is one.
        var version = DocumentCaptureUpgrader.ReadDeclaredVersion(json);
        if (version is < 1 or > SchemaVersions.DocumentCaptureCurrent)
        {
            throw new NotSupportedException(
                $"This project capture is schema v{version}, and an index can be made only of v1 to v{SchemaVersions.DocumentCaptureCurrent}.");
        }

        if (version == 1 && hasDeclarations)
            throw new JsonException("A version 1 capture has no declarations; this one has, so it is neither version.");
        if (version == 1 && seen.Rows)
            throw new JsonException("A version 1 capture has no tables; this one has, so it is neither version.");

        return DocumentCaptureFile.Parse(json);
    }

    private static string Hex(byte[] hash) => Convert.ToHexString(hash).ToLowerInvariant();

    /// <summary>The tokens of a JSON stream, of which only the value at hand is in memory.</summary>
    private sealed class Tokens(Stream content, IncrementalHash hash)
    {
        // .NET has no string or array much above 1 GB. A value is held as text and goes through several more
        // forms, so it gets less: the limit of an entry, which the checks of the stream refuse first, and room for
        // the white space and colon before it.
        private const int LargestToken = 1 << 30;
        private const int LargestValue = CaptureLimits.MaxEntryBytes + (1 << 20);

        private byte[] _buffer = new byte[1 << 16];
        private int _start;
        private int _end;
        private bool _atStart = true;
        private bool _final;
        private JsonReaderState _state;


        public long BytesRead { get; private set; }

        /// <summary>False at the end. <paramref name="name"/> is set for a property name.</summary>
        public bool Next(out JsonTokenType type, out string? name)
        {
            while (true)
            {
                var reader = Reader();
                if (reader.Read())
                {
                    type = reader.TokenType;
                    name = type == JsonTokenType.PropertyName ? Name(ref reader) : null;
                    Advance(ref reader);
                    return true;
                }

                if (_final)
                {
                    type = JsonTokenType.None;
                    name = null;
                    return false;
                }

                Fill();
            }
        }

        /// <summary>The text of the value after a property name.</summary>
        public string Value()
        {
            while (true)
            {
                var reader = Reader();
                if (reader.Read())
                {
                    var start = _start + (int)reader.TokenStartIndex;
                    if (reader.TrySkip())
                    {
                        var text = Encoding.UTF8.GetString(_buffer, start, _start + (int)reader.BytesConsumed - start);
                        Advance(ref reader);
                        return text;
                    }
                }

                Fill(LargestValue);
            }
        }

        /// <summary>Pass over the value after a property name without holding it in memory.</summary>
        public void Skip()
        {
            var depth = 0;
            while (true)
            {
                var reader = Reader();
                while (reader.Read())
                {
                    if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                        depth++;
                    else if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
                        depth--;

                    if (depth == 0)
                    {
                        Advance(ref reader);
                        return;
                    }
                }

                Advance(ref reader);
                Fill();
            }
        }

        private Utf8JsonReader Reader() => new(_buffer.AsSpan(_start, _end - _start), _final, _state);

        private void Advance(ref Utf8JsonReader reader)
        {
            _start += (int)reader.BytesConsumed;
            _state = reader.CurrentState;
        }

        private static string Name(ref Utf8JsonReader reader)
        {
            try
            {
                return reader.GetString()!;
            }
            catch (InvalidOperationException ex)
            {
                throw new JsonException("A property name is not valid text.", ex);
            }
        }


        private void Fill(int largest = LargestToken)
        {
            // For an incomplete document the reader itself throws once it knows that nothing follows.
            if (_final)
                throw new JsonException("The document ends too early.");

            if (_start > 0)
            {
                Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                _end -= _start;
                _start = 0;
            }

            if (_end == _buffer.Length)
            {
                if (_end >= largest)
                    throw new NotSupportedException($"One value or node of the document is larger than {largest >> 20} MB, which is too large to index.");
                Array.Resize(ref _buffer, (int)Math.Min(_buffer.Length * 2L, largest));
            }

            var free = _buffer.Length - _end;
            var read = content.ReadAtLeast(_buffer.AsSpan(_end), free, throwOnEndOfStream: false);
            hash.AppendData(_buffer, _end, read);
            _final = read < free;
            // UTF-8, like every limit, is checked by the stream (CaptureLimits.Checked) as the bytes arrive.
            _end += read;
            BytesRead += read;

            if (_atStart && _buffer.AsSpan(0, _end).StartsWith(Encoding.UTF8.Preamble))
                _start = Encoding.UTF8.Preamble.Length;
            _atStart = false;
        }
    }
}
