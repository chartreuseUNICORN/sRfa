using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace sRvt.Serialization;

/// <summary>
/// Lays out compact JSON as it is written: the line layout of a project capture, or two-space indentation. Only
/// white space is added, so the order, the text of numbers and the escapes all stay.
/// </summary>
/// <remarks>
/// <para>
/// <b>Lines</b> (docs/SCHEMA-V2-DESIGN.md, "The line layout"): the top-level object one member per line, the
/// line tables one entry per line, the objects on the way to a line table one member per line, everything else
/// compact. An empty container is written inline.
/// </para>
/// <para>
/// The input must be compact: white space outside strings is dropped. The last LF is the caller's to write.
/// No <c>Span</c> here, for the reason <see cref="CanonicalJsonStreamWriter"/> gives.
/// </para>
/// </remarks>
internal sealed class JsonLayout : Stream
{
    /// <summary>The line tables of a project capture, as paths of member names from the root.</summary>
    private static readonly HashSet<string> Tables = new(StringComparer.Ordinal)
    {
        "declarations/parameters", "declarations/types", "geometry", "nodes", "types", "coverage/classes",
        "coverage/notCaptured", "warnings"
    };

    /// <summary>The objects on the way to a line table.</summary>
    private static readonly HashSet<string> Paths = new(StringComparer.Ordinal) { "", "declarations", "coverage", "tables" };

    /// <summary>Every member of this object is a line table: <c>tables</c> holds one for each class.</summary>
    private const string TableOfTables = "tables";

    private readonly Stream _destination;
    private readonly bool _indented;
    private readonly byte[] _output = new byte[1 << 16];
    private int _used;

    /// <summary>The open containers are the first <see cref="_depth"/>; those after them are used again.</summary>
    private readonly List<Frame> _frames = new();

    private int _depth;
    private bool _inString;
    private bool _escape;
    private bool _capturing;
    private readonly List<byte> _key = new();

    /// <summary>A container just opened that breaks lines, not yet known to be empty.</summary>
    private bool _pendingOpen;

    /// <param name="destination">Gets the laid-out bytes. Left open.</param>
    /// <param name="layout">Which layout.</param>
    public JsonLayout(Stream destination, CaptureLayout layout)
    {
        _destination = destination;
        _indented = layout == CaptureLayout.Indented;
    }

    private enum Mode
    {
        /// <summary>One member or item per line, with the path of each member's key followed.</summary>
        Path,

        /// <summary>One entry per line, each entry compact.</summary>
        Table,

        Compact
    }

    private sealed class Frame
    {
        public Mode Mode;
        public bool IsObject;
        public string Path = "";
        public string? Key;
        public bool ExpectKey;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        var end = offset + count;
        for (var i = offset; i < end; i++) Take(buffer[i]);
    }

    public override void WriteByte(byte value) => Take(value);

    private void Take(byte b)
    {
        if (_inString)
        {
            Emit(b);
            if (_escape)
            {
                _escape = false;
                if (_capturing) _key.Add(b);
                return;
            }

            if (b == (byte)'\\')
            {
                _escape = true;
                if (_capturing) _key.Add(b);
                return;
            }

            if (b == (byte)'"')
            {
                _inString = false;
                if (_capturing)
                {
                    _capturing = false;
                    Top!.Key = KeyText();
                }

                return;
            }

            if (_capturing) _key.Add(b);
            return;
        }

        if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') return;

        if (_pendingOpen)
        {
            _pendingOpen = false;
            if (b is (byte)'}' or (byte)']')
            {
                Emit(b);
                _depth--;
                return;
            }

            NewLine(_depth);
        }

        switch (b)
        {
            case (byte)'"':
                Emit(b);
                _inString = true;
                if (Top is { IsObject: true, ExpectKey: true } frame)
                {
                    frame.ExpectKey = false;
                    if (frame.Mode == Mode.Path)
                    {
                        _capturing = true;
                        _key.Clear();
                    }
                }

                break;

            case (byte)'{' or (byte)'[':
                Open(b == (byte)'{');
                Emit(b);
                if (Breaks(Top!)) _pendingOpen = true;
                break;

            case (byte)'}' or (byte)']':
                if (Breaks(Top!)) NewLine(_depth - 1);
                Emit(b);
                _depth--;
                break;

            case (byte)',':
                Emit(b);
                if (Top is { } current)
                {
                    if (current.IsObject) current.ExpectKey = true;
                    if (Breaks(current)) NewLine(_depth);
                }

                break;

            case (byte)':':
                Emit(b);
                if (_indented) Emit((byte)' ');
                break;

            default:
                Emit(b);
                break;
        }
    }

    private Frame? Top => _depth == 0 ? null : _frames[_depth - 1];

    private bool Breaks(Frame frame) => _indented || frame.Mode != Mode.Compact;

    private void Open(bool isObject)
    {
        var parent = Top;
        if (_depth == _frames.Count) _frames.Add(new Frame());
        var frame = _frames[_depth++];
        frame.IsObject = frame.ExpectKey = isObject;
        frame.Path = "";
        frame.Key = null;
        if (parent is null)
        {
            frame.Mode = Mode.Path;
        }
        else if (parent.Mode == Mode.Path && parent.IsObject && parent.Key is { } key)
        {
            var path = parent.Path.Length == 0 ? key : parent.Path + "/" + key;
            frame.Path = path;
            frame.Mode = Tables.Contains(path) || parent.Path == TableOfTables ? Mode.Table
                : Paths.Contains(path) && isObject ? Mode.Path : Mode.Compact;
        }
        else
        {
            frame.Mode = Mode.Compact;
        }
    }

    private string KeyText()
    {
        var chars = new char[_key.Count];
        for (var i = 0; i < chars.Length; i++) chars[i] = (char)_key[i];
        return new string(chars);
    }

    private void NewLine(int depth)
    {
        Emit((byte)'\n');
        if (!_indented) return;
        for (var level = 0; level < depth; level++)
        {
            Emit((byte)' ');
            Emit((byte)' ');
        }
    }

    private void Emit(byte b)
    {
        if (_used == _output.Length) Drain();
        _output[_used++] = b;
    }

    private void Drain()
    {
        if (_used == 0) return;
        _destination.Write(_output, 0, _used);
        _used = 0;
    }

    /// <summary>Writes the final LF and hands everything to the destination.</summary>
    public void End()
    {
        Emit((byte)'\n');
        Drain();
        _destination.Flush();
    }

    /// <summary>Hands what is laid out to the destination, without flushing that: a flush per block would only cut a compressed form into pieces.</summary>
    public override void Flush() => Drain();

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
}
