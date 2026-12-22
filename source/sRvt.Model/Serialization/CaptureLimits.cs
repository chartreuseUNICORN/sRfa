// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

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
/// Every byte of a document belongs to a piece with a limit: a string, a number, a literal or a run of white space
/// is a token, and each kind of token has its limit; and every value outside the maps of entries is inside a unit
/// (an entry, a row, a top-level member), which has its limit. So no reader holds more than a limit's worth of text
/// for one piece. The limits do not bound the whole file: a reader that holds the whole text still needs memory in
/// proportion to it.
/// </para>
/// </remarks>
public static class CaptureLimits
{
    /// <summary>
    /// The longest JSON string, in bytes of its UTF-8 text once its escapes are read: 16 MiB. As written it is at most
    /// six times that, when every character is a <c>\u</c> escape.
    /// </summary>
    public const int MaxStringBytes = 16 << 20;

    /// <summary>
    /// The longest unit a reader holds at once, in bytes as written from the first byte of its value to the last:
    /// 128 MiB. A unit is an entry of <c>nodes</c> or of <c>geometry</c>, a row of a table of <c>tables</c>, or any
    /// other top-level member, and a map of entries that is not an object is one unit. The line of an entry in the
    /// line layout is its key and its value: the value is what the limit counts.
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
    /// The longest number, in bytes as written: 64. A double written by this library takes at most 24
    /// (<c>-2.2250738585072014E-308</c>) and a long 20.
    /// </summary>
    public const int MaxNumberBytes = 64;

    /// <summary>
    /// The longest run of white space between two tokens: 4096 bytes. The indented layout writes at most a line feed
    /// and two spaces for each of <see cref="MaxDepth"/> levels, 129.
    /// </summary>
    public const int MaxWhitespaceBytes = 4096;

    /// <summary>The most members of the top-level object: 4096. A capture has about a dozen.</summary>
    public const int MaxTopLevelMembers = 4096;

    /// <summary>
    /// A read-only stream of the bytes of <paramref name="json"/>, unchanged, that throws <see cref="JsonException"/> at
    /// the first byte that breaks a limit, that is not JSON or not UTF-8, that gives a name twice in one object, or
    /// that ends half of a surrogate pair written as an escape. Disposing it disposes <paramref name="json"/>.
    /// </summary>
    /// <remarks>
    /// A document cut short is refused when the stream is read to its end, so that a text read whole through it is one
    /// whole JSON value, which the scans of checked text rely on.
    /// </remarks>
    public static Stream Checked(Stream json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));
        return new CheckedStream(json, new JsonTextCheck(), leaveOpen: false);
    }

    /// <summary>As <see cref="Checked(Stream)"/>; disposing it leaves <paramref name="json"/> open, and ends the reading ahead in it first.</summary>
    internal static Stream Checked(Stream json, bool leaveOpen)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));
        return new CheckedStream(json, new JsonTextCheck(), leaveOpen);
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
        catch (JsonTextRefusedException) when (source is System.IO.Compression.GZipStream)
        {
            var rest = new byte[1 << 16];
            while (source.Read(rest, 0, rest.Length) > 0)
            {
            }

            throw;
        }
    }

    /// <summary>
    /// Texts already checked whole, so that one read by <see cref="CanonicalJson.ReadText"/> is not checked again by
    /// each reader it is handed to. Strings do not change, so the same string is the same text. Held weakly.
    /// </summary>
    private static readonly ConditionalWeakTable<string, object> CheckedTexts = new();

    private static readonly object Mark = new();

    /// <summary>
    /// The shortest text that <see cref="Check"/> remembers once it passes: 1 MiB, a whole document or a large piece of
    /// one. A shorter text is checked again if it is handed on, which costs less than remembering it: each text
    /// remembered holds a handle that every collection of the garbage collector visits, even the smallest, so a reader
    /// that checks a million nodes and remembered each would pay for a million handles at every collection.
    /// </summary>
    private const int RememberedLength = 1 << 20;

    /// <summary>One check for each thread, reset for each text, so that checking a small text allocates nothing.</summary>
    [ThreadStatic] private static JsonTextCheck? _reused;

    /// <summary>The same checks over text already in memory; throws as <see cref="Checked"/> does.</summary>
    internal static void Check(string json)
    {
        if (IsChecked(json)) return;
        var check = _reused ??= new JsonTextCheck();
        // A refusal leaves it part way through a text; the reset is what makes it whole again.
        check.Reset();
        check.Feed(json);
        check.End();
        if (json.Length >= RememberedLength) MarkChecked(json);
    }

    /// <summary>Whether <paramref name="json"/> is a text <see cref="MarkChecked"/> was told of.</summary>
    internal static bool IsChecked(string json) => CheckedTexts.TryGetValue(json, out _);

    /// <summary>Records that <paramref name="json"/> passed the checks whole, as every byte of it was fed to one check.</summary>
    internal static string MarkChecked(string json)
    {
        if (json.Length > 0 && !IsChecked(json)) CheckedTexts.Add(json, Mark);
        return json;
    }

    /// <summary>
    /// What <paramref name="serialize"/> returns, with the refusal by System.Text.Json of a value nested too deep given in
    /// the words of the other refusals of this library. It names that a possible cycle, with its own limit for the part
    /// at hand rather than the document's; its text is kept as the inner exception.
    /// </summary>
    /// <remarks>
    /// Only an exception System.Text.Json throws itself is taken for that; one a converter throws goes up as it is. The
    /// serializer throws no other <see cref="JsonException"/> in writing the types of this library; given another type
    /// (<see cref="CanonicalJson.Serialize{T}"/> takes any), one it throws for that type is in these words too, its own
    /// text kept as the inner exception.
    /// </remarks>
    internal static T Serializing<T>(Func<T> serialize)
    {
        try
        {
            return serialize();
        }
        catch (JsonException exception) when (exception is not JsonTextRefusedException && exception.Source == "System.Text.Json")
        {
            throw new JsonTextRefusedException(
                $"The capture is not written, because no reader would take the text back: a value in it nests objects and arrays deeper than {MaxDepth} levels, the most a reader takes, or holds itself (docs/FORMAT.md, \"Limits\").",
                exception);
        }
    }

    /// <summary>
    /// A write-only stream that passes every byte to <paramref name="destination"/> once the checks every reader makes
    /// have taken it, so this library never writes a text that it would refuse to read (docs/FORMAT.md, "Limits").
    /// A refusal is a <see cref="JsonTextRefusedException"/> that says so. Disposing it leaves
    /// <paramref name="destination"/> open.
    /// </summary>
    internal static Stream CheckedForWriting(Stream destination) =>
        destination as WriteCheckStream ?? new WriteCheckStream(destination ?? throw new ArgumentNullException(nameof(destination)));

    private sealed class WriteCheckStream(Stream inner) : Stream
    {
        private readonly JsonTextCheck _check = new();

        /// <summary>
        /// The first refusal, given again for every later write: a writer disposed after one flushes what it holds once
        /// more, and the check, left part way through the text, would refuse that in words about the wrong byte.
        /// </summary>
        private JsonTextRefusedException? _refused;

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (_refused is not null) throw new JsonTextRefusedException(_refused.Message);
            try
            {
                _check.Feed(buffer, offset, count);
            }
            catch (JsonTextRefusedException refused)
            {
                _refused = new JsonTextRefusedException("The capture is not written, because no reader would take the text back: " + refused.Message);
                throw _refused;
            }

            inner.Write(buffer, offset, count);
        }

        public override void Flush() => inner.Flush();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>
    /// Hands out only bytes the check has taken. Chunks are read and checked on the thread pool, up to
    /// <see cref="Ahead"/> of them before the caller takes them, so the check works while the caller parses and the
    /// caller seldom waits for it: a parser reads in bursts, a whole value before it looks at any of it. One task at a
    /// time touches <c>inner</c> and the check; a refusal reaches the caller after every chunk checked before it.
    /// </summary>
    private sealed class CheckedStream(Stream inner, JsonTextCheck check, bool leaveOpen) : Stream
    {
        private const int Chunk = 1 << 16;

        /// <summary>
        /// The most chunks read and checked and not yet handed out, 4 MiB: the memory the check may run ahead by. More
        /// is slower for a reader that is slower than the check, as an index is: chunks checked long before they are
        /// read have left the processor's cache by then (measured on a capture of a million rows: 32 MiB took half a
        /// second longer than 4 MiB).
        /// </summary>
        private const int Ahead = 64;

        private readonly object _gate = new();
        private readonly Queue<(byte[] Bytes, int Length)> _checked = new();
        private readonly Stack<byte[]> _free = new();
        private int _made;
        private bool _pumping, _done, _stopped;
        private System.Runtime.ExceptionServices.ExceptionDispatchInfo? _failure;

        private byte[]? _current;
        private int _at, _length;
        private bool _ended;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (buffer is null) throw new ArgumentNullException(nameof(buffer));
            if (_stopped) throw new ObjectDisposedException(nameof(CheckedStream));
            if (count == 0) return 0;
            if (_at == _length)
            {
                if (_ended) return 0;
                if (!Fill()) return 0;
            }

            var n = Math.Min(count, _length - _at);
            Buffer.BlockCopy(_current!, _at, buffer, offset, n);
            _at += n;
            return n;
        }

        /// <summary>Makes the next checked chunk current, waiting for it if need be; false at the end of the text.</summary>
        private bool Fill()
        {
            lock (_gate)
            {
                if (_stopped) throw new ObjectDisposedException(nameof(CheckedStream));
                if (_current is not null) _free.Push(_current);
                _current = null;
                _at = _length = 0;
                while (true)
                {
                    StartPump();
                    if (_checked.Count > 0)
                    {
                        var (bytes, length) = _checked.Dequeue();
                        StartPump();
                        if (length == 0)
                        {
                            _free.Push(bytes);
                            _ended = true;
                            return false;
                        }

                        _current = bytes;
                        _length = length;
                        return true;
                    }

                    _failure?.Throw();
                    Monitor.Wait(_gate);
                }
            }
        }

        /// <summary>Starts a task to read and check chunks, unless one runs, the text has ended or room has run out. Under the lock.</summary>
        private void StartPump()
        {
            if (_pumping || _done || _stopped || (_free.Count == 0 && _made >= Ahead)) return;
            _pumping = true;
            try
            {
                Task.Run(Pump);
            }
            catch
            {
                // No task, so nothing will clear the mark; the caller gets the failure instead of a wait.
                _pumping = false;
                throw;
            }
        }

        /// <summary>
        /// Reads and checks chunks until there is no room for another, the text ends, a check fails or the stream is
        /// disposed. Every way out of it tells a waiting reader: a failure outside the read and the check, such as no
        /// memory for a chunk, ends the text as a refusal does, rather than leaving the reader to wait for a chunk that
        /// never comes.
        /// </summary>
        private void Pump()
        {
            try
            {
                PumpChunks();
            }
            catch (Exception exception)
            {
                lock (_gate)
                {
                    _failure ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
                    _done = true;
                    _pumping = false;
                    Monitor.PulseAll(_gate);
                }
            }
        }

        private void PumpChunks()
        {
            while (true)
            {
                byte[] chunk;
                lock (_gate)
                {
                    if (_done || _stopped || (_free.Count == 0 && _made >= Ahead))
                    {
                        _pumping = false;
                        Monitor.PulseAll(_gate);
                        return;
                    }

                    if (_free.Count > 0)
                    {
                        chunk = _free.Pop();
                    }
                    else
                    {
                        chunk = new byte[Chunk];
                        _made++;
                    }
                }

                int read = 0;
                Exception? failure = null;
                try
                {
                    read = inner.Read(chunk, 0, chunk.Length);
                    if (read < 0 || read > chunk.Length)
                        throw new IOException($"The stream gave {read} bytes for a read of {chunk.Length}, which no stream may.");
                    check.Feed(inner, chunk, 0, read);
                    if (read == 0) check.End();
                }
                catch (Exception exception)
                {
                    failure = exception;
                }

                lock (_gate)
                {
                    if (failure is not null)
                    {
                        _failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure);
                        _done = true;
                    }
                    else
                    {
                        _checked.Enqueue((chunk, read));
                        if (read == 0) _done = true;
                    }

                    Monitor.PulseAll(_gate);
                }
            }
        }

        /// <remarks>
        /// The task in flight may be in a read of <c>inner</c>, so this waits for that read to end before it disposes
        /// <c>inner</c>: a read that never ends, as from a network stream whose other end has gone quiet, keeps this
        /// waiting too. It does not give up after a time, because the task would go on touching a stream that its
        /// owner then thinks free; a caller that needs a bound puts it on <c>inner</c>, as a read timeout.
        /// </remarks>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                lock (_gate)
                {
                    _stopped = true;
                    while (_pumping) Monitor.Wait(_gate);
                }

                if (!leaveOpen) inner.Dispose();
            }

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
internal sealed class JsonTextRefusedException(string message, Exception? inner = null) : JsonException(message, inner);

/// <summary>
/// Checks JSON text as it arrives, a byte at a time, against the grammar of JSON (RFC 8259), UTF-8, and
/// <see cref="CaptureLimits"/>; refuses half of a surrogate pair written as <c>\uD800</c> to <c>\uDFFF</c>, which is
/// valid JSON and not valid text, and a name given twice in one object.
/// </summary>
/// <remarks>
/// <para>
/// <b>Tokens.</b> A string is at most <see cref="CaptureLimits.MaxStringBytes"/> once read, a number at most
/// <see cref="CaptureLimits.MaxNumberBytes"/>, a literal is <c>true</c>, <c>false</c> or <c>null</c>, and a run of
/// white space is at most <see cref="CaptureLimits.MaxWhitespaceBytes"/>. Everything else is one byte of structure.
/// </para>
/// <para>
/// <b>Units.</b> The value of a top-level member is a unit, except an object under <c>nodes</c>, <c>geometry</c> or
/// <c>tables</c>, whose members are units in turn (under <c>tables</c>, an object's members are rows), and a top-level
/// value that is not an object. The names are compared as written once their escapes are read, and in their case:
/// <c>Nodes</c> is a top-level member like any other, the stricter reading.
/// </para>
/// <para>
/// <b>Names.</b> Each object keeps a fingerprint of each of its names, 128 bits, until it closes, and refuses a name
/// it has seen. The keys of <c>nodes</c> and of every table of <c>tables</c> are one set, because a key is in one place
/// only, and the keys of <c>geometry</c> another; both are kept to the end of the document. What is kept is 20 bytes
/// and at most four slots of 4 bytes for each name: of the objects open at once (the top-level object, which has at
/// most <see cref="CaptureLimits.MaxTopLevelMembers"/>, and the objects inside one unit, whose names are fewer than a
/// fifth of its bytes), and of every key of the maps of entries: measured on a million keys, 29 to 39 bytes held for
/// each, as the arrays have grown by doubling, and up to about 80 for a moment while they double. Every reader holds
/// each key anyway, in more memory than that. Two different names
/// with the same fingerprint would be taken for one: by chance, never in practice; by design, only in a file made to
/// be refused. The fingerprint starts from a random value for each process, so a file cannot aim its names at one
/// slot; it is not a keyed cryptographic hash.
/// </para>
/// <para>
/// A document cut short is refused by <see cref="End"/>, which the checked stream calls when its source ends and the
/// check of a string after its last character.
/// </para>
/// </remarks>
internal sealed class JsonTextCheck
{
    // What comes next, outside a token.
    private const byte ExpectValue = 0, ExpectValueOrClose = 1, ExpectNameOrClose = 2, ExpectName = 3,
        ExpectColon = 4, ExpectCommaOrClose = 5, ExpectNothing = 6, ExpectMarkByte2 = 7, ExpectMarkByte3 = 8;

    // The token at hand.
    private const byte NoToken = 0, StringToken = 1, NumberToken = 2, LiteralToken = 3;

    // Where a number is.
    private const byte NumMinus = 0, NumZero = 1, NumInt = 2, NumDot = 3, NumFrac = 4, NumE = 5, NumESign = 6, NumExp = 7;

    // What a container is. EntryMap is the object of nodes, ShapeMap that of geometry.
    private const byte PlainObject = 0, RootObject = 1, EntryMap = 2, TableMap = 3, RowMap = 4, ArrayContainer = 5, ShapeMap = 6;

    // What the next value is, decided by its name.
    private const byte RoleNone = 0, RoleRoot = 1, RoleEntriesOrUnit = 2, RoleTablesOrUnit = 3, RoleTable = 4,
        RoleEntry = 5, RoleRow = 6, RoleDeclarations = 7, RoleMember = 8;

    /// <summary>MethodImplOptions.AggressiveOptimization, which netstandard2.0 does not name: the hot loop is compiled optimized at once, not after a tier of slow code. .NET Framework ignores it.</summary>
    private const MethodImplOptions Hot = (MethodImplOptions)512;

    private const ulong Prime1 = 0x100000001B3UL, Prime2 = 0x9E3779B97F4A7C15UL;

    /// <summary>
    /// The start of each fingerprint, random for each process, so that a file cannot be made to aim many names at one
    /// place of the table that holds them, which would make the check slow (hash flooding).
    /// </summary>
    private static readonly ulong Basis1 = Random64() | 1, Basis2 = Random64();

    private static ulong Random64()
    {
        var bytes = new byte[8];
        using (var random = System.Security.Cryptography.RandomNumberGenerator.Create()) random.GetBytes(bytes);
        return BitConverter.ToUInt64(bytes, 0);
    }

    /// <summary>A check of a whole document.</summary>
    public JsonTextCheck()
    {
    }

    /// <summary>
    /// Makes this a new check of a whole document, as the constructor does, keeping only what it allocated, which
    /// holds nothing of the text before: the names of each object are cleared when the object opens.
    /// </summary>
    public void Reset()
    {
        _first = 0;
        _position = 0;
        _state = ExpectValue;
        _token = NoToken;
        _whitespace = 0;
        _depth = 0;
        _role = RoleRoot;
        _nodeKeys?.Clear();
        _shapeKeys?.Clear();
        _tables = 0;
        _tableLength = 0;
        _entriesAreNodes = false;
        _tokenStart = 0;
        _decoded = 0;
        _isName = false;
        _escape = false;
        _hexLeft = 0;
        _code = 0;
        _high = -1;
        _utfLeft = 0;
        _utfLow = _utfHigh = 0;
        _hash1 = _hash2 = 0;
        _keyLength = 0;
        _number = 0;
        _literal = string.Empty;
        _literalAt = 0;
        _unitStart = -1;
        _unitEnd = long.MaxValue;
        _unitDepth = 0;
        _unitLimit = 0;
        _unitName = string.Empty;
        _depthLimit = CaptureLimits.MaxDepth;
    }

    /// <summary>
    /// A check of one value alone, as an entry of <c>nodes</c> is: the same limits, and no byte-order mark. Call
    /// <see cref="End"/> after its last byte.
    /// </summary>
    public static JsonTextCheck Value() => new() { _role = RoleEntry, _first = -1 };

    /// <summary>Refuses a document, or a value checked by <see cref="Value"/>, that its bytes do not complete.</summary>
    public void End()
    {
        var complete = _token switch
        {
            NoToken => _state == ExpectNothing,
            NumberToken => _number is NumZero or NumInt or NumFrac or NumExp && _depth == 0,
            _ => false
        };
        if (!complete) Refuse($"The text ends before its value does, at byte {_position}.");
    }

    /// <summary>The place of the first byte of a document, which may be a byte-order mark; -1 for a value alone.</summary>
    private long _first;

    private long _position;
    private byte _state = ExpectValue;
    private byte _token = NoToken;
    private int _whitespace;

    // Containers: the kind of each open one, by depth (1 is the outermost), and its names.
    private int _depth;
    private readonly byte[] _kinds = new byte[CaptureLimits.MaxDepth + 1];
    private readonly NameSet?[] _names = new NameSet?[CaptureLimits.MaxDepth + 1];
    private byte _role = RoleRoot;

    // The keys of the maps of entries: nodes and the rows of every table are one set of keys, geometry another. A key
    // of the first is tagged with where it is: 0 for nodes, n for the nth table.
    private NameSet? _nodeKeys, _shapeKeys;
    private int _tables;
    private readonly byte[] _table = new byte[KeptBytes];
    private int _tableLength;
    private bool _entriesAreNodes;

    // The string at hand.
    private long _tokenStart;
    private long _decoded;
    private bool _isName;
    private bool _escape;
    private int _hexLeft;
    private int _code;
    private int _high = -1;
    private int _utfLeft;
    private int _utfLow, _utfHigh;
    private ulong _hash1, _hash2;

    /// <summary>How much of a name is kept as it is: enough to match a top-level name, and to say which name a message means.</summary>
    private const int KeptBytes = 256;

    private readonly byte[] _key = new byte[KeptBytes];
    private int _keyLength;

    // The number or literal at hand.
    private byte _number;
    private string _literal = string.Empty;
    private int _literalAt;

    // The unit at hand.
    private long _unitStart = -1;
    private long _unitEnd = long.MaxValue;
    private int _unitDepth;
    private long _unitLimit;
    private string _unitName = string.Empty;

    /// <summary>
    /// The deepest nesting the unit at hand may reach, counted from the document: <see cref="CaptureLimits.MaxDepth"/>,
    /// and one less in an entry of <c>nodes</c>, which version 2 writes one level deeper, as a row of a table. Otherwise a
    /// file of version 1 that every reader takes could not be written as version 2 (docs/FORMAT.md, "Limits").
    /// </summary>
    private int _depthLimit = CaptureLimits.MaxDepth;

    /// <summary>What a byte is outside a string: 1 white space, 2 a digit, 0 anything else.</summary>
    private static readonly byte[] Outside = MakeOutside();

    /// <summary>Whether a byte inside a string stands for itself: printable ASCII but the quote and the backslash.</summary>
    private static readonly bool[] Plain = MakePlain();

    private static byte[] MakeOutside()
    {
        var table = new byte[256];
        table[' '] = table['\n'] = table['\r'] = table['\t'] = 1;
        for (var c = '0'; c <= '9'; c++) table[c] = 2;
        return table;
    }

    private static bool[] MakePlain()
    {
        var table = new bool[256];
        for (var c = 0x20; c < 0x80; c++) table[c] = c != '"' && c != '\\';
        return table;
    }

    [MethodImpl(Hot)]
    public void Feed(byte[] buffer, int offset, int count)
    {
        var end = offset + count;
        // The position of buffer[i] in the text is basis + i.
        var basis = _position - offset;
        var i = offset;
        var outside = Outside;
        while (i < end)
        {
            switch (_token)
            {
                case StringToken:
                    i = InString(buffer, i, end, basis);
                    continue;
                case NumberToken:
                    i = InNumber(buffer, i, end, basis);
                    continue;
                case LiteralToken:
                {
                    var b = buffer[i];
                    if (b != _literal[_literalAt]) Refuse(NotJson(b, basis + i));
                    if (++_literalAt == _literal.Length)
                    {
                        _token = NoToken;
                        ValueEnded();
                    }

                    i++;
                    continue;
                }
            }

            var c = buffer[i];
            if (outside[c] == 1)
            {
                // A run of white space.
                var start = i++;
                while (i < end)
                {
                    // Indentation is most of the white space: eight spaces at a time.
                    if (i + 8 <= end && BitConverter.ToUInt64(buffer, i) == 0x2020202020202020UL)
                    {
                        i += 8;
                        continue;
                    }

                    if (outside[buffer[i]] != 1) break;
                    i++;
                }
                _whitespace += i - start;
                if (_whitespace > CaptureLimits.MaxWhitespaceBytes)
                    // At the byte that goes over the limit, wherever the reads split the run.
                    Refuse($"The document has more than {CaptureLimits.MaxWhitespaceBytes} bytes of white space in a row at byte {basis + i - (_whitespace - CaptureLimits.MaxWhitespaceBytes)}, the most a reader takes (docs/FORMAT.md, \"Limits\").");
                if (_state is ExpectMarkByte2 or ExpectMarkByte3) Refuse(NotJson(c, basis + start));
                continue;
            }

            var at = basis + i;
            if (at >= _unitEnd) Refuse(TooLong());
            _whitespace = 0;
            Structure(c, at);
            i++;
        }

        _position = basis + end;
    }

    /// <summary>The same checks over text in memory, as the UTF-8 bytes it stands for.</summary>
    public void Feed(string text)
    {
        // Kept for the next text: a node or a shape is checked on its own, and most are short.
        var encoder = _encoder ??= StrictUtf8.GetEncoder();
        encoder.Reset();
        var size = Math.Max(1, Math.Min(8192, text.Length));
        if (_chars is null || _chars.Length < size)
        {
            _chars = new char[size];
            _bytes = new byte[3 * size + 4];
        }

        var chars = _chars;
        var bytes = _bytes!;
        for (var next = 0; next < text.Length;)
        {
            var take = Math.Min(chars.Length, text.Length - next);
            text.CopyTo(next, chars, 0, take);
            var done = next + take >= text.Length;
            int length;
            try
            {
                length = encoder.GetBytes(chars, 0, take, bytes, 0, done);
            }
            catch (EncoderFallbackException)
            {
                // Text in memory can hold half a pair as it is; JSON text cannot.
                // A high surrogate at the end of the part before is held by the encoder, and not yet counted.
                _position += BytesBefore(text, next > 0 && char.IsHighSurrogate(text[next - 1]) ? next - 1 : next);
                Refuse(HalfPair(_position));
                return;
            }

            Feed(bytes, 0, length);
            next += take;
        }
    }

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private Encoder? _encoder;
    private char[]? _chars;
    private byte[]? _bytes;

    /// <summary>The UTF-8 bytes of <paramref name="text"/> from <paramref name="from"/> to its first half of a pair.</summary>
    private static long BytesBefore(string text, int from)
    {
        long count = 0;
        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                count += 4;
                i++;
            }
            else if (char.IsSurrogate(c))
            {
                return count;
            }
            else
            {
                count += c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
            }
        }

        return count;
    }

    // ---- outside tokens ----

    /// <summary>A byte outside any token that is not white space.</summary>
    [MethodImpl(Hot)]
    private void Structure(byte b, long at)
    {
        switch (_state)
        {
            case ExpectValue:
                if (at == _first) First(b, at);
                else Value(b, at);
                break;
            case ExpectValueOrClose:
                if (b == ']') Close(at, array: true);
                else Value(b, at);
                break;
            case ExpectNameOrClose:
                if (b == '}') Close(at, array: false);
                else if (b == '"') StartString(at, name: true);
                else Refuse(NotJson(b, at));
                break;
            case ExpectName:
                if (b == '"') StartString(at, name: true);
                else Refuse(NotJson(b, at));
                break;
            case ExpectColon:
                if (b != ':') Refuse(NotJson(b, at));
                _state = ExpectValue;
                break;
            case ExpectCommaOrClose:
                var array = _kinds[_depth] == ArrayContainer;
                if (b == ',')
                {
                    _state = array ? ExpectValue : ExpectName;
                    _role = RoleNone;
                }
                else if (b == (array ? ']' : '}'))
                {
                    Close(at, array);
                }
                else
                {
                    Refuse(NotJson(b, at));
                }

                break;
            case ExpectNothing:
                Refuse($"The document goes on after its end at byte {at}.");
                break;
            case ExpectMarkByte2:
                if (b != 0xBB) Refuse(NotUtf8(at));
                _state = ExpectMarkByte3;
                break;
            case ExpectMarkByte3:
                if (b != 0xBF) Refuse(NotUtf8(at));
                _state = ExpectValue;
                break;
        }
    }

    /// <summary>The first byte: a UTF-8 byte-order mark is read past; a UTF-16 or UTF-32 text is refused in words that say so.</summary>
    private void First(byte b, long at)
    {
        switch (b)
        {
            case 0xEF:
                _state = ExpectMarkByte2;
                return;
            case 0xFE or 0xFF or 0x00:
                Refuse("The document is not UTF-8: it begins as UTF-16 or UTF-32 text does. A capture is UTF-8 (docs/FORMAT.md, \"Two layouts, one content\").");
                return;
            default:
                Value(b, at);
                return;
        }
    }

    [MethodImpl(Hot)]
    private void Value(byte b, long at)
    {
        switch (b)
        {
            case (byte)'{':
                Open(at, array: false);
                return;
            case (byte)'[':
                Open(at, array: true);
                return;
            case (byte)'"':
                BeginScalar(at);
                StartString(at, name: false);
                return;
            case (byte)'-' or (>= (byte)'0' and <= (byte)'9'):
                BeginScalar(at);
                _token = NumberToken;
                _tokenStart = at;
                _number = b == '-' ? NumMinus : b == '0' ? NumZero : NumInt;
                return;
            case (byte)'t':
                StartLiteral(at, "true");
                return;
            case (byte)'f':
                StartLiteral(at, "false");
                return;
            case (byte)'n':
                StartLiteral(at, "null");
                return;
            case (byte)'N' or (byte)'I':
                Refuse(NonFinite(at));
                return;
            default:
                Refuse(NotJson(b, at));
                return;
        }
    }

    private void StartLiteral(long at, string literal)
    {
        BeginScalar(at);
        _token = LiteralToken;
        _literal = literal;
        _literalAt = 1;
    }

    private void BeginScalar(long at)
    {
        if (_unitStart < 0) StartUnitFor(at, isObject: false);
    }

    [MethodImpl(Hot)]
    private void Open(long at, bool array)
    {
        var kind = array ? ArrayContainer : PlainObject;
        if (_unitStart < 0) kind = StartUnitFor(at, isObject: !array) ?? kind;

        if (++_depth > _depthLimit)
            Refuse(_depthLimit == CaptureLimits.MaxDepth
                ? $"The document nests objects and arrays deeper than {CaptureLimits.MaxDepth} levels at byte {at}, the most a reader takes (docs/FORMAT.md, \"Limits\")."
                : $"The document nests objects and arrays deeper than {_depthLimit} levels in an entry of nodes at byte {at}, the most a reader takes there, because version 2 writes a node one level deeper, in a table (docs/FORMAT.md, \"Limits\").");

        _kinds[_depth] = kind;
        if (kind is PlainObject or RootObject or TableMap) (_names[_depth] ??= new NameSet()).Clear();
        _state = array ? ExpectValueOrClose : ExpectNameOrClose;
        _role = RoleNone;
    }

    [MethodImpl(Hot)]
    private void Close(long at, bool array)
    {
        if (_depth == 0 || (_kinds[_depth] == ArrayContainer) != array) Refuse(NotJson(array ? (byte)']' : (byte)'}', at));
        _depth--;
        ValueEnded();
    }

    /// <summary>A value has ended: a scalar, or a container closed back to the depth it was opened at.</summary>
    [MethodImpl(Hot)]
    private void ValueEnded()
    {
        if (_unitStart >= 0 && _depth == _unitDepth)
        {
            _unitStart = -1;
            _unitEnd = long.MaxValue;
            _depthLimit = CaptureLimits.MaxDepth;
        }

        _state = _depth == 0 ? ExpectNothing : ExpectCommaOrClose;
        _role = RoleNone;
    }

    /// <summary>
    /// Starts the unit a value outside any unit begins, or, for an object that is a map of entries, says what kind of
    /// container it is instead.
    /// </summary>
    private byte? StartUnitFor(long at, bool isObject)
    {
        switch (_role)
        {
            case RoleRoot:
                if (isObject) return RootObject;
                StartUnit(at, CaptureLimits.MaxEntryBytes, "A document that is not an object");
                return null;
            case RoleEntriesOrUnit:
                if (isObject) return _entriesAreNodes ? EntryMap : ShapeMap;
                StartUnit(at, CaptureLimits.MaxEntryBytes, "A top-level member");
                return null;
            case RoleTablesOrUnit:
                if (isObject) return TableMap;
                StartUnit(at, CaptureLimits.MaxEntryBytes, "A top-level member");
                return null;
            case RoleTable:
                if (isObject) return RowMap;
                StartUnit(at, CaptureLimits.MaxEntryBytes, "A table of tables");
                return null;
            case RoleEntry:
                StartUnit(at, CaptureLimits.MaxEntryBytes, "An entry of nodes or geometry");
                if (_depth > 0 && _kinds[_depth] == EntryMap) _depthLimit = CaptureLimits.MaxDepth - 1;
                return null;
            case RoleRow:
                StartUnit(at, CaptureLimits.MaxEntryBytes, "A row of tables");
                return null;
            case RoleDeclarations:
                StartUnit(at, CaptureLimits.MaxDeclarationsBytes, "declarations");
                return null;
            default:
                StartUnit(at, CaptureLimits.MaxEntryBytes, "A top-level member");
                return null;
        }
    }

    private void StartUnit(long at, long limit, string name)
    {
        _unitStart = at;
        _unitEnd = at + limit;
        _unitDepth = _depth;
        _unitLimit = limit;
        _unitName = name;
    }

    /// <summary>What the value after the name just read is.</summary>
    [MethodImpl(Hot)]
    private void NameRead()
    {
        _state = ExpectColon;
        _role = _kinds[_depth] switch
        {
            RootObject => (_entriesAreNodes = KeyIs("nodes")) || KeyIs("geometry") ? RoleEntriesOrUnit
                : KeyIs(CaptureCodec.TablesName) ? RoleTablesOrUnit
                : KeyIs("declarations") ? RoleDeclarations
                : RoleMember,
            EntryMap or ShapeMap => RoleEntry,
            TableMap => RoleTable,
            RowMap => RoleRow,
            _ => RoleNone
        };
    }

    private bool KeyIs(string name)
    {
        if (_keyLength != name.Length) return false;
        for (var i = 0; i < name.Length; i++)
        {
            if (_key[i] != name[i]) return false;
        }

        return true;
    }

    // ---- numbers ----

    /// <returns>
    /// The index of the next byte to read. When the number has ended, the token is over and that byte, which is not
    /// part of it, is read as structure.
    /// </returns>
    [MethodImpl(Hot)]
    private int InNumber(byte[] buffer, int i, int end, long basis)
    {
        var outside = Outside;
        while (i < end)
        {
            // A run of digits, where digits go on.
            if (_number is NumInt or NumFrac or NumExp)
            {
                var start = i;
                while (i < end && outside[buffer[i]] == 2) i++;
                if (basis + i - _tokenStart > CaptureLimits.MaxNumberBytes) Refuse(LongNumber());
                if (i == end) return i;
            }

            if (!NumberByte(buffer[i], basis + i)) return i;
            i++;
        }

        return i;
    }

    private string LongNumber() =>
        $"A number in the document is longer than {CaptureLimits.MaxNumberBytes} bytes at byte {_tokenStart}, the most a reader takes (docs/FORMAT.md, \"Limits\").";

    /// <returns>Whether the byte is part of the number; when it is not, the number has ended and the byte is structure.</returns>
    [MethodImpl(Hot)]
    private bool NumberByte(byte b, long at)
    {
        var digit = b is >= (byte)'0' and <= (byte)'9';
        byte next;
        switch (_number)
        {
            case NumMinus:
                if (b == 'I') Refuse(NonFinite(at));
                next = b == '0' ? NumZero : digit ? NumInt : byte.MaxValue;
                break;
            case NumZero:
                next = b == '.' ? NumDot : b is (byte)'e' or (byte)'E' ? NumE : (byte)(byte.MaxValue - 1);
                break;
            case NumInt:
                next = digit ? NumInt : b == '.' ? NumDot : b is (byte)'e' or (byte)'E' ? NumE : (byte)(byte.MaxValue - 1);
                break;
            case NumDot:
                next = digit ? NumFrac : byte.MaxValue;
                break;
            case NumFrac:
                next = digit ? NumFrac : b is (byte)'e' or (byte)'E' ? NumE : (byte)(byte.MaxValue - 1);
                break;
            case NumE:
                next = b is (byte)'+' or (byte)'-' ? NumESign : digit ? NumExp : byte.MaxValue;
                break;
            case NumESign:
                next = digit ? NumExp : byte.MaxValue;
                break;
            default:
                next = digit ? NumExp : (byte)(byte.MaxValue - 1);
                break;
        }

        if (next == byte.MaxValue) Refuse(NotJson(b, at)); // a number cut short: "1.", "1e", "-"
        if (next == byte.MaxValue - 1)
        {
            // The number ended at the byte before.
            _token = NoToken;
            ValueEnded();
            return false;
        }

        if (at - _tokenStart + 1 > CaptureLimits.MaxNumberBytes) Refuse(LongNumber());
        _number = next;
        return true;
    }

    // ---- strings ----

    /// <remarks>An escape, a UTF-8 sequence and a high surrogate are over when a string ends, so they need no reset here.</remarks>
    [MethodImpl(Hot)]
    private void StartString(long at, bool name)
    {
        _token = StringToken;
        _tokenStart = at;
        _decoded = 0;
        _isName = name;
        if (!name) return;

        _hash1 = Basis1;
        _hash2 = Basis2;
        _keyLength = 0;
    }

    /// <returns>The index of the next byte to read.</returns>
    [MethodImpl(Hot)]
    private int InString(byte[] buffer, int i, int end, long basis)
    {
        // The plain run: printable ASCII that is neither quote nor backslash, outside an escape or a UTF-8 sequence.
        if (!_escape && _hexLeft == 0 && _utfLeft == 0 && _high < 0)
        {
            var start = i;
            var plain = Plain;
            if (_isName)
            {
                var h1 = _hash1;
                var h2 = _hash2;
                var key = _key;
                var keyLength = _keyLength;
                while (i < end)
                {
                    var c = buffer[i];
                    if (!plain[c]) break;
                    h1 = (h1 ^ c) * Prime1;
                    h2 = ((h2 << 7) | (h2 >> 57)) + c;
                    if (keyLength < key.Length) key[keyLength] = c;
                    keyLength++;
                    i++;
                }

                _hash1 = h1;
                _hash2 = h2;
                _keyLength = keyLength;
            }
            else
            {
                while (i < end && plain[buffer[i]]) i++;
            }

            if (i > start)
            {
                _decoded += i - start;
                if (_decoded > CaptureLimits.MaxStringBytes) Refuse(LongString(basis + i - 1));
                if (basis + i > _unitEnd) Refuse(TooLong());
            }

            if (i == end) return i;
            if (buffer[i] == '"')
            {
                // The common end: no escape or sequence pending.
                if (basis + i >= _unitEnd) Refuse(TooLong());
                _token = NoToken;
                if (_isName) EndName();
                else ValueEnded();
                return i + 1;
            }
        }

        var b = buffer[i];
        var at = basis + i;
        if (at >= _unitEnd) Refuse(TooLong());

        if (_escape)
        {
            _escape = false;
            if (b == 'u')
            {
                _hexLeft = 4;
                _code = 0;
                return i + 1;
            }

            if (_high >= 0) Refuse(HalfPair(at));
            var decoded = b switch
            {
                (byte)'"' => '"',
                (byte)'\\' => '\\',
                (byte)'/' => '/',
                (byte)'b' => '\b',
                (byte)'f' => '\f',
                (byte)'n' => '\n',
                (byte)'r' => '\r',
                (byte)'t' => '\t',
                _ => -1
            };
            if (decoded < 0) Refuse($"The document is not JSON: '\\{Printable(b)}' is not an escape, at byte {at}.");
            Emit((byte)decoded, at);
            return i + 1;
        }

        if (_hexLeft > 0)
        {
            var digit = b is >= (byte)'0' and <= (byte)'9' ? b - '0' : b is >= (byte)'a' and <= (byte)'f' ? b - 'a' + 10 : b is >= (byte)'A' and <= (byte)'F' ? b - 'A' + 10 : -1;
            if (digit < 0) Refuse($"The document is not JSON: a \\u escape needs four hexadecimal digits, at byte {at}.");
            _code = (_code << 4) | digit;
            if (--_hexLeft == 0) Escaped(_code, at);
            return i + 1;
        }

        if (_utfLeft > 0)
        {
            if (b < _utfLow || b > _utfHigh) Refuse(NotUtf8(at));
            _utfLow = 0x80;
            _utfHigh = 0xBF;
            _utfLeft--;
            Emit(b, at);
            return i + 1;
        }

        if (_high >= 0 && b != '\\') Refuse(HalfPair(at));

        switch (b)
        {
            case (byte)'"':
                _token = NoToken;
                if (_isName)
                    EndName();
                else
                    ValueEnded();
                return i + 1;
            case (byte)'\\':
                _escape = true;
                return i + 1;
            case < 0x20:
                Refuse($"The document is not JSON: a text holds the control character U+{b:X4} as it is, at byte {at}; JSON writes it as an escape.");
                break;
            case < 0x80:
                Emit(b, at);
                return i + 1;
        }

        // The first byte of a UTF-8 sequence (RFC 3629): not an overlong form, a surrogate (CESU-8) or past U+10FFFF.
        switch (b)
        {
            case >= 0xC2 and <= 0xDF:
                _utfLeft = 1;
                _utfLow = 0x80;
                _utfHigh = 0xBF;
                break;
            case 0xE0:
                _utfLeft = 2;
                _utfLow = 0xA0;
                _utfHigh = 0xBF;
                break;
            case 0xED:
                _utfLeft = 2;
                _utfLow = 0x80;
                _utfHigh = 0x9F;
                break;
            case >= 0xE1 and <= 0xEF:
                _utfLeft = 2;
                _utfLow = 0x80;
                _utfHigh = 0xBF;
                break;
            case 0xF0:
                _utfLeft = 3;
                _utfLow = 0x90;
                _utfHigh = 0xBF;
                break;
            case >= 0xF1 and <= 0xF3:
                _utfLeft = 3;
                _utfLow = 0x80;
                _utfHigh = 0xBF;
                break;
            case 0xF4:
                _utfLeft = 3;
                _utfLow = 0x80;
                _utfHigh = 0x8F;
                break;
            default:
                Refuse(NotUtf8(at));
                break;
        }

        Emit(b, at);
        return i + 1;
    }

    private void Escaped(int code, long at)
    {
        if (code is >= 0xD800 and <= 0xDBFF)
        {
            if (_high >= 0) Refuse(HalfPair(at));
            _high = code;
            return;
        }

        if (code is >= 0xDC00 and <= 0xDFFF)
        {
            if (_high < 0) Refuse(HalfPair(at));
            var scalar = 0x10000 + ((_high - 0xD800) << 10) + (code - 0xDC00);
            _high = -1;
            Emit((byte)(0xF0 | (scalar >> 18)), at);
            Emit((byte)(0x80 | ((scalar >> 12) & 0x3F)), at);
            Emit((byte)(0x80 | ((scalar >> 6) & 0x3F)), at);
            Emit((byte)(0x80 | (scalar & 0x3F)), at);
            return;
        }

        if (_high >= 0) Refuse(HalfPair(at));
        if (code < 0x80)
        {
            Emit((byte)code, at);
        }
        else if (code < 0x800)
        {
            Emit((byte)(0xC0 | (code >> 6)), at);
            Emit((byte)(0x80 | (code & 0x3F)), at);
        }
        else
        {
            Emit((byte)(0xE0 | (code >> 12)), at);
            Emit((byte)(0x80 | ((code >> 6) & 0x3F)), at);
            Emit((byte)(0x80 | (code & 0x3F)), at);
        }
    }

    /// <summary>A byte of the text as read: counted, and for a name kept in its fingerprint.</summary>
    [MethodImpl(Hot)]
    private void Emit(byte b, long at)
    {
        if (++_decoded > CaptureLimits.MaxStringBytes) Refuse(LongString(at));
        if (!_isName) return;
        _hash1 = (_hash1 ^ b) * Prime1;
        _hash2 = ((_hash2 << 7) | (_hash2 >> 57)) + b;
        if (_keyLength < _key.Length) _key[_keyLength] = b;
        _keyLength++;
    }

    [MethodImpl(Hot)]
    private void EndName()
    {
        if (_keyLength > _key.Length) _keyLength = _key.Length + 1; // longer than any name compared
        var kind = _kinds[_depth];
        var tag = kind == RowMap ? _tables : 0;
        var names = kind switch
        {
            EntryMap or RowMap => _nodeKeys ??= new NameSet(),
            ShapeMap => _shapeKeys ??= new NameSet(),
            _ => _names[_depth]!
        };

        var before = names.Add(_hash1 ^ (ulong)_decoded, _hash2, tag);
        if (before >= 0) Refuse(Repeated(kind, before));
        if (kind == RootObject && names.Count > CaptureLimits.MaxTopLevelMembers)
            Refuse($"The document has more than {CaptureLimits.MaxTopLevelMembers} top-level members at byte {_tokenStart}, the most a reader takes (docs/FORMAT.md, \"Limits\").");
        if (kind == TableMap)
        {
            // The rows that follow are this table's.
            _tables++;
            _tableLength = Math.Min(_keyLength, _key.Length);
            Buffer.BlockCopy(_key, 0, _table, 0, _tableLength);
        }

        NameRead();
    }

    /// <summary>The refusal of the name at hand, which <paramref name="kind"/> has seen before, tagged <paramref name="before"/>.</summary>
    private string Repeated(byte kind, int before)
    {
        const string Once = "(docs/FORMAT.md, \"Limits\")";
        var name = Text(_key, _keyLength);
        var at = _tokenStart;
        var place = kind switch
        {
            EntryMap => "$['nodes']",
            ShapeMap => "$['geometry']",
            RowMap => $"$['{CaptureCodec.TablesName}']['{Text(_table, _tableLength)}']",
            _ => null
        };

        if (kind == TableMap)
            return $"The document names the table '{name}' twice in $['{CaptureCodec.TablesName}'], at byte {at}; a table is named once {Once}.";
        if (place is null)
            return $"The document gives the name '{name}' twice in one object, at byte {at}; a name is given once {Once}.";
        if (kind == ShapeMap || before == (kind == RowMap ? _tables : 0))
            return $"The document gives the key '{name}' twice in {place}, at byte {at}; a key is given once {Once}.";

        var other = before == 0 ? "$['nodes']" : $"another table of $['{CaptureCodec.TablesName}']";
        return $"The document gives the key '{name}' in {place} at byte {at}, and in {other} before it; a key is in one place only {Once}.";
    }

    /// <summary>What is kept of a name, for a message.</summary>
    private static string Text(byte[] kept, int length)
    {
        var text = Encoding.UTF8.GetString(kept, 0, Math.Min(length, kept.Length));
        return length > kept.Length ? text + "..." : text;
    }

    // ---- messages ----

    private string TooLong() =>
        $"{_unitName} is longer than {_unitLimit >> 20} MiB at byte {_unitStart}, the most a reader takes (docs/FORMAT.md, \"Limits\").";

    private static string LongString(long at) =>
        $"A text in the document is longer than {CaptureLimits.MaxStringBytes >> 20} MiB at byte {at}, the most a reader takes (docs/FORMAT.md, \"Limits\").";

    private static string HalfPair(long at) =>
        $"The document holds a text that is not valid Unicode: half of a surrogate pair, at byte {at}.";

    private static string NotUtf8(long at) => $"The document is not valid UTF-8 at byte {at}.";

    private static string NonFinite(long at) =>
        $"The document holds NaN or Infinity as a bare word at byte {at}, which is not JSON; a capture writes a number that is not finite as the string \"NaN\", \"Infinity\" or \"-Infinity\".";

    /// <remarks>A zero byte in the first four is how UTF-16 and UTF-32 text without a mark begins, whatever the state.</remarks>
    private static string NotJson(byte b, long at) =>
        b == 0 && at < 4 ? "The document is not UTF-8: it holds a zero byte as UTF-16 or UTF-32 text does. A capture is UTF-8 (docs/FORMAT.md, \"Two layouts, one content\")." :
        b >= 0x80 ? $"The document is not JSON: the byte 0x{b:X2} is outside a string, at byte {at}."
            : $"The document is not JSON: '{Printable(b)}' is not expected at byte {at}.";

    private static string Printable(byte b) => b is >= 0x20 and < 0x7F ? ((char)b).ToString() : $"\\u{b:X4}";

    private static void Refuse(string message) => throw new JsonTextRefusedException(message);

    /// <summary>
    /// The fingerprints of the names of one object, or of the keys of a map of entries, each with a tag that says where
    /// it was: 20 bytes for each, and a table of at most four ints for each.
    /// </summary>
    private sealed class NameSet
    {
        private const int Small = 8;
        private ulong[] _first = new ulong[Small];
        private ulong[] _second = new ulong[Small];
        private int[] _tags = new int[Small];
        private int[]? _table;
        private int _placed;

        public int Count { get; private set; }

        public void Clear()
        {
            Count = 0;
            _placed = 0;
            if (_first.Length > 1024)
            {
                _first = new ulong[Small];
                _second = new ulong[Small];
                _tags = new int[Small];
            }

            if (_table is null) return;
            if (_table.Length > 1024) _table = null;
            else Array.Clear(_table, 0, _table.Length);
        }

        /// <returns>-1 when the name is new and now held; otherwise the tag it was held with.</returns>
        [MethodImpl(Hot)]
        public int Add(ulong first, ulong second, int tag)
        {
            if (Count < Small)
            {
                for (var i = 0; i < Count; i++)
                {
                    if (_first[i] == first && _second[i] == second) return _tags[i];
                }
            }
            else
            {
                if (_table is null || (long)Count * 2 >= _table.Length) Rebuild();
                while (_placed < Count) Place(_placed++);
                var mask = _table!.Length - 1;
                for (var slot = Slot(first, second, mask);; slot = (slot + 1) & mask)
                {
                    var held = _table[slot];
                    if (held == 0) break;
                    if (_first[held - 1] == first && _second[held - 1] == second) return _tags[held - 1];
                }
            }

            if (Count == _first.Length)
            {
                var size = (int)Math.Min((long)Count * 2, int.MaxValue / 8);
                if (size <= Count) Refuse($"The document has more than {Count} names in one object or map, more than a reader can hold.");
                Array.Resize(ref _first, size);
                Array.Resize(ref _second, size);
                Array.Resize(ref _tags, size);
            }

            _first[Count] = first;
            _second[Count] = second;
            _tags[Count] = tag;
            Count++;
            return -1;
        }

        /// <summary>The place of a fingerprint in the table: from every bit of both halves, mixed (MurmurHash3's finalizer).</summary>
        private static int Slot(ulong first, ulong second, int mask)
        {
            var k = first ^ (second * Prime2);
            k ^= k >> 33;
            k *= 0xFF51AFD7ED558CCDUL;
            k ^= k >> 33;
            k *= 0xC4CEB9FE1A85EC53UL;
            k ^= k >> 33;
            return (int)k & mask;
        }

        private void Rebuild()
        {
            long size = 32;
            while (size < (long)Count * 4) size <<= 1;
            _table = new int[size];
            _placed = 0;
        }

        private void Place(int index)
        {
            var mask = _table!.Length - 1;
            var slot = Slot(_first[index], _second[index], mask);
            while (_table[slot] != 0) slot = (slot + 1) & mask;
            _table[slot] = index + 1;
        }
    }
}