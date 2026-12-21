// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.IO;
using System.Text.Json;

namespace sRvt.Serialization;

/// <summary>
/// The largest pieces of a document that the readers of this library take (docs/FORMAT.md, "Limits"). A file that
/// breaks one is refused with a <see cref="JsonException"/> that names the limit, before the piece is held in memory.
/// </summary>
/// <remarks>
/// <para>
/// Every reader checks the bytes as they arrive: a file read whole through <see cref="CanonicalJson.ReadText"/>, a
/// file read an entry at a time, a fetch and an index. So a file that one of them refuses, all of them refuse, with
/// the same words.
/// </para>
/// <para>
/// The limits are many times what real captures hold, and they bound what a hostile file can make a reader allocate
/// for one piece. They do not bound the whole file: a reader that holds the whole text still needs memory in
/// proportion to it.
/// </para>
/// </remarks>
public static class CaptureLimits
{
    /// <summary>The longest JSON string, in bytes as written between its quotes (escapes as written): 16 MiB.</summary>
    public const int MaxStringBytes = 16 << 20;

    /// <summary>
    /// The longest unit a reader holds at once, in bytes as written: 128 MiB. A unit is an entry of <c>nodes</c> or of
    /// <c>geometry</c>, a row of a table of <c>tables</c>, or any other top-level member. It is also the longest line
    /// of the line layout.
    /// </summary>
    public const int MaxEntryBytes = 128 << 20;

    /// <summary>The longest <c>declarations</c> member, in bytes as written: 16 MiB.</summary>
    public const int MaxDeclarationsBytes = 16 << 20;

    /// <summary>The longest shape in <c>declarations</c>, in characters: 4096.</summary>
    public const int MaxShapeLength = 4096;

    /// <summary>The most shapes in <c>declarations</c>, member shapes and parameter definitions together: 262,144.</summary>
    public const int MaxDeclaredShapes = 1 << 18;

    /// <summary>The deepest nesting of objects and arrays: 64, the default of System.Text.Json, which every reader uses.</summary>
    public const int MaxDepth = 64;

    /// <summary>
    /// A read-only stream of the bytes of <paramref name="json"/>, unchanged, that throws <see cref="JsonException"/> at
    /// the first byte that breaks a limit, or that ends half of a surrogate pair written as an escape. Disposing it
    /// disposes <paramref name="json"/>.
    /// </summary>
    public static Stream Checked(Stream json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));
        return new CheckedStream(json, new JsonTextCheck());
    }

    /// <summary>
    /// A refusal of bytes read from a gzip stream waits for the rest of it: a broken gzip file decompresses to anything,
    /// and its checksum is compared only at the end. So it is called broken (an <see cref="InvalidDataException"/>)
    /// rather than too long. The rest is read and held nowhere: time, not memory.
    /// </summary>
    internal static void Feed(this JsonTextCheck check, Stream source, byte[] buffer, int offset, int count)
    {
        try
        {
            check.Feed(buffer, offset, count);
        }
        catch (RefusedTextException) when (source is System.IO.Compression.GZipStream)
        {
            var rest = new byte[1 << 16];
            while (source.Read(rest, 0, rest.Length) > 0)
            {
            }

            throw;
        }
    }

    /// <summary>The same checks over text already in memory; throws as <see cref="Checked"/> does.</summary>
    internal static void Check(string json) => new JsonTextCheck().Feed(json);

    private sealed class CheckedStream(Stream inner, JsonTextCheck check) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            check.Feed(inner, buffer, offset, read);
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>A refusal of the text before it is parsed; the same for every reader, so none goes on to another way of reading.</summary>
internal sealed class RefusedTextException(string message) : JsonException(message);

/// <summary>
/// Checks JSON text as it arrives, a byte or character at a time, against <see cref="CaptureLimits"/>, and for half
/// of a surrogate pair written as <c>\uD800</c> to <c>\uDFFF</c>, which is valid JSON and not valid text.
/// </summary>
/// <remarks>
/// <para>
/// It follows only strings, escapes and nesting, which is enough on any JSON text: outside strings there are no
/// backslashes or quotes. Text that is not JSON can be refused here in other words than the parser's; either way it
/// is refused.
/// </para>
/// <para>
/// A unit starts at the colon after its key and ends at the comma or brace after its value. The key of a top-level
/// member is compared ignoring case, as the model binds it; one written with escapes counts as another member, which
/// is the stricter reading.
/// </para>
/// </remarks>
internal sealed class JsonTextCheck
{
    private const int Other = 0, Map = 1, Tables = 2;

    private long _position;
    private int _depth;

    private bool _inString;
    private bool _escape;
    private int _hexLeft;
    private int _code;
    private bool _wantLow;
    private long _stringStart;

    // The key of the top-level member at hand: its first bytes, whether it had more, and whether it had an escape.
    private readonly byte[] _key = new byte[16];
    private int _keyLength;
    private bool _keyOdd;
    private bool _keyCapture;
    private int _mode = Other;

    private long _unitStart = -1;
    private int _unitDepth;
    private long _unitLimit;
    private string _unitName = string.Empty;

    public void Feed(byte[] buffer, int offset, int count)
    {
        var end = offset + count;
        for (var i = offset; i < end; i++) Step(buffer[i], 1);
    }

    public void Feed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            int weight;
            if (c < 0x80)
            {
                weight = 1;
            }
            else if (c < 0x800)
            {
                weight = 2;
            }
            else if (char.IsSurrogate(c))
            {
                // Text in memory can hold half a pair as it is; JSON text cannot.
                if (char.IsHighSurrogate(c) ? i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])
                        : i == 0 || !char.IsHighSurrogate(text[i - 1]))
                {
                    Refuse(HalfPair());
                }

                weight = 2;
            }
            else
            {
                weight = 3;
            }

            Step(c, weight);
        }
    }

    private void Step(int c, int weight)
    {
        var at = _position;
        _position += weight;

        if (_inString)
        {
            InString(c, at);
            return;
        }

        switch (c)
        {
            case '"':
                _inString = true;
                _stringStart = at;
                _keyCapture = _depth == 1;
                if (_keyCapture)
                {
                    _keyLength = 0;
                    _keyOdd = false;
                }

                break;
            case '{' or '[':
                if (++_depth > CaptureLimits.MaxDepth)
                    Refuse($"The document nests objects and arrays deeper than {CaptureLimits.MaxDepth} levels at byte {at}, the most a reader takes (docs/FORMAT.md, \"Limits\").");
                break;
            case '}' or ']':
                EndUnit(at);
                _depth--;
                break;
            case ',':
                EndUnit(at);
                break;
            case ':':
                Colon(at);
                break;
        }

        if (_unitStart >= 0 && _position - _unitStart > _unitLimit) Refuse(TooLong());
    }

    private void InString(int c, long at)
    {
        // The bytes between the quotes so far, this one included unless it is the closing quote.
        var closing = c == '"' && !_escape && _hexLeft == 0;
        if (!closing && _position - _stringStart - 1 > CaptureLimits.MaxStringBytes)
            Refuse($"A text in the document is longer than {CaptureLimits.MaxStringBytes >> 20} MiB at byte {at}, the most a reader takes (docs/FORMAT.md, \"Limits\").");
        if (_unitStart >= 0 && _position - _unitStart > _unitLimit) Refuse(TooLong());

        if (_hexLeft > 0)
        {
            var digit = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : c is >= 'A' and <= 'F' ? c - 'A' + 10 : -1;
            if (digit < 0)
            {
                _hexLeft = 0; // not JSON: the parser says so
                return;
            }

            _code = (_code << 4) | digit;
            if (--_hexLeft == 0) Escaped(_code);
            return;
        }

        if (_escape)
        {
            _escape = false;
            if (c == 'u')
            {
                _hexLeft = 4;
                _code = 0;
            }
            else if (_wantLow)
            {
                Refuse(HalfPair());
            }

            return;
        }

        if (c == '\\')
        {
            _escape = true;
            _keyOdd = true;
            return;
        }

        if (_wantLow) Refuse(HalfPair());

        if (c == '"')
        {
            _inString = false;
            return;
        }

        if (_keyCapture)
        {
            if (_keyLength < _key.Length && c < 0x80) _key[_keyLength++] = (byte)c;
            else _keyOdd = true;
        }
    }

    private void Escaped(int code)
    {
        if (code is >= 0xD800 and <= 0xDBFF)
        {
            if (_wantLow) Refuse(HalfPair());
            _wantLow = true;
        }
        else if (code is >= 0xDC00 and <= 0xDFFF)
        {
            if (!_wantLow) Refuse(HalfPair());
            _wantLow = false;
        }
        else if (_wantLow)
        {
            Refuse(HalfPair());
        }
    }

    private void Colon(long at)
    {
        if (_depth == 1)
        {
            _mode = _keyOdd ? Other
                : KeyIs("nodes") || KeyIs("geometry") ? Map
                : KeyIs(CaptureCodec.TablesName) ? Tables
                : Other;
            if (_mode == Other)
            {
                var declarations = !_keyOdd && KeyIs("declarations");
                StartUnit(at, declarations ? CaptureLimits.MaxDeclarationsBytes : CaptureLimits.MaxEntryBytes,
                    declarations ? "declarations" : "A top-level member");
            }
        }
        else if (_mode == Map && _depth == 2)
        {
            StartUnit(at, CaptureLimits.MaxEntryBytes, "An entry of nodes or geometry");
        }
        else if (_mode == Tables && _depth == 3)
        {
            StartUnit(at, CaptureLimits.MaxEntryBytes, "A row of tables");
        }
    }

    private void StartUnit(long at, long limit, string name)
    {
        _unitStart = at;
        _unitDepth = _depth;
        _unitLimit = limit;
        _unitName = name;
    }

    private void EndUnit(long at)
    {
        if (_unitStart < 0 || _depth != _unitDepth) return;
        if (at - _unitStart > _unitLimit) Refuse(TooLong());
        _unitStart = -1;
    }

    private bool KeyIs(string name)
    {
        if (_keyLength != name.Length) return false;
        for (var i = 0; i < name.Length; i++)
        {
            var c = _key[i];
            if (c is >= (byte)'A' and <= (byte)'Z') c = (byte)(c + 32);
            if (c != name[i]) return false;
        }

        return true;
    }

    private string TooLong() =>
        $"{_unitName} is longer than {_unitLimit >> 20} MiB at byte {_unitStart}, the most a reader takes (docs/FORMAT.md, \"Limits\").";

    private string HalfPair() =>
        $"The document holds a text that is not valid Unicode: half of a surrogate pair, at byte {_position - 1}.";

    private static void Refuse(string message) => throw new RefusedTextException(message);
}
