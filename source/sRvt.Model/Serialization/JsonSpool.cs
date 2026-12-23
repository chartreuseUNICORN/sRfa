// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.IO;
using System.Text.Json;

namespace sRvt.Serialization;

/// <summary>Where one JSON value is in a <see cref="JsonSpool"/>.</summary>
internal readonly struct SpoolPlace(long offset, int length)
{
    public long Offset { get; } = offset;

    public int Length { get; } = length;
}

/// <summary>
/// JSON values put aside in a temporary file, each to be read back on its own. In memory are the last one added and
/// the last one read, no others.
/// </summary>
/// <remarks>
/// The file is made with the first value, and deleted when this is disposed, or by the system when the process ends
/// without that. Nobody else can open it meanwhile. Whatever goes wrong with it is a <see cref="SpoolFileException"/>.
/// </remarks>
/// <param name="directory">Where the file goes. Null for the user's temporary folder.</param>
internal sealed class JsonSpool(string? directory) : IDisposable
{
    private readonly MemoryStream _added = new();
    private Utf8JsonWriter? _writer;
    private FileStream? _file;
    private long _length;
    private byte[] _read = new byte[1 << 16];
    private bool _disposed;

    /// <summary>Whether <see cref="_added"/> holds the last value in the file, not one that failed part way.</summary>
    private bool _holdsLast;

    /// <summary>Adds <paramref name="value"/> as <paramref name="options"/> convert it.</summary>
    /// <exception cref="JsonException">As <see cref="CaptureLimits.Serializing{T}"/>.</exception>
    public SpoolPlace Add(object? value, Type type, JsonSerializerOptions options)
    {
        _holdsLast = false;
        _added.SetLength(0);
        CaptureLimits.Serializing(() =>
        {
            JsonSerializer.Serialize(_added, value, type, options);
            return true;
        });
        return Append();
    }

    /// <summary>Adds the one value <paramref name="write"/> writes.</summary>
    public SpoolPlace Add(Action<Utf8JsonWriter> write)
    {
        _holdsLast = false;
        _added.SetLength(0);
        if (_writer is null) _writer = new Utf8JsonWriter(_added, CaptureCodec.WriterOptions);
        else _writer.Reset();
        write(_writer);
        _writer.Flush();
        return Append();
    }

    private SpoolPlace Append()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(JsonSpool));
        var place = new SpoolPlace(_length, (int)_added.Length);
        try
        {
            _file ??= new FileStream(
                Path.Combine(directory ?? Path.GetTempPath(), "sRvt-" + Guid.NewGuid().ToString("N") + ".spool"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);

            if (_file.Position != _length) _file.Position = _length;
            _file.Write(_added.GetBuffer(), 0, place.Length);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new SpoolFileException("The temporary file of a capture could not be written: " + exception.Message, exception);
        }

        _length += place.Length;
        _holdsLast = true;
        return place;
    }

    public JsonDocument Parse(SpoolPlace place)
    {
        using var bytes = Bytes(place);
        return JsonDocument.Parse(bytes);
    }

    /// <summary>The bytes of the value there, which stay as they are only until the next value is added or read.</summary>
    public MemoryStream Bytes(SpoolPlace place)
    {
        // The last value added is still here, so that one read as it is added costs no read of the file.
        if (_holdsLast && place.Offset + place.Length == _length && place.Length == _added.Length)
            return new MemoryStream(_added.GetBuffer(), 0, place.Length, writable: false);

        if (_read.Length < place.Length) _read = new byte[Math.Max(place.Length, _read.Length * 2)];
        try
        {
            if (_file!.Position != place.Offset) _file.Position = place.Offset;
            var done = 0;
            while (done < place.Length)
            {
                var n = _file.Read(_read, done, place.Length - done);
                if (n == 0) throw new EndOfStreamException("It is shorter than it should be.");
                done += n;
            }
        }
        catch (IOException exception)
        {
            throw new SpoolFileException("The temporary file of a capture could not be read back: " + exception.Message, exception);
        }

        return new MemoryStream(_read, 0, place.Length, writable: false);
    }

    public void Dispose()
    {
        _disposed = true;
        _file?.Dispose();
        _file = null;
    }
}
