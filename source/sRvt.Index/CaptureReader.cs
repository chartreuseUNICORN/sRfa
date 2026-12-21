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
        while (json.Next(out type, out var name) && type == JsonTokenType.PropertyName)
        {
            // The deserializer ignores case too.
            var section = name!.ToLowerInvariant();
            if (section is "nodes" or "geometry" or "types" or "declarations" or "tables")
            {
                if (!large.Add(section))
                    throw new JsonException($"{section} appears more than once (property names match regardless of case).");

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

        var text = envelope.Append('}').ToString();
        return (ValidText(() => ParseEnvelope(text, declarations is not null, seen)), Hex(hash.GetHashAndReset()));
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
        // forms, so it gets less.
        private const int LargestToken = 1 << 30;
        private const int LargestValue = 1 << 27;

        private byte[] _buffer = new byte[1 << 16];
        private int _start;
        private int _end;
        private bool _atStart = true;
        private bool _final;
        private JsonReaderState _state;

        // The JSON reader does not look at the bytes of a string, and decoding it would put U+FFFD for wrong ones.
        private readonly Decoder _utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true).GetDecoder();
        private readonly char[] _chars = new char[1 << 16];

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

        private void RequireUtf8(ReadOnlySpan<byte> bytes)
        {
            try
            {
                bool completed;
                do
                {
                    _utf8.Convert(bytes, _chars, _final, out var used, out _, out completed);
                    bytes = bytes[used..];
                } while (!completed);
            }
            catch (DecoderFallbackException ex)
            {
                throw new JsonException("The document is not valid UTF-8.", ex);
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
                Array.Resize(ref _buffer, _buffer.Length * 2);
            }

            var free = _buffer.Length - _end;
            var read = content.ReadAtLeast(_buffer.AsSpan(_end), free, throwOnEndOfStream: false);
            hash.AppendData(_buffer, _end, read);
            _final = read < free;
            RequireUtf8(_buffer.AsSpan(_end, read));
            _end += read;
            BytesRead += read;

            if (_atStart && _buffer.AsSpan(0, _end).StartsWith(Encoding.UTF8.Preamble))
                _start = Encoding.UTF8.Preamble.Length;
            _atStart = false;
        }
    }
}
