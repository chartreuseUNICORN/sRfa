using System.IO;
using System.IO.Compression;
using sRvt.Serialization;

namespace sRvt.Capture.Project;

/// <summary>
/// What a capture file weighs as written and what it would weigh without indentation and zipped, in
/// bytes. Revit-free, so that it is tested headlessly.
/// </summary>
internal sealed class CaptureSize
{
    private CaptureSize(long indented, long compact, long indentedZipped, long compactZipped)
    {
        Indented = indented;
        Compact = compact;
        IndentedZipped = indentedZipped;
        CompactZipped = compactZipped;
    }

    public long Indented { get; }

    public long Compact { get; }

    public long IndentedZipped { get; }

    public long CompactZipped { get; }

    /// <param name="json">A canonical JSON file's bytes.</param>
    public static CaptureSize Of(byte[] json)
    {
        var bytes = CanonicalJson.Compact(json);
        return new CaptureSize(json.LongLength, bytes.LongLength, Zipped(json), Zipped(bytes));
    }

    private static long Zipped(byte[] bytes)
    {
        using var target = new MemoryStream();
        using (var zip = new GZipStream(target, CompressionLevel.Optimal, leaveOpen: true))
            zip.Write(bytes, 0, bytes.Length);
        return target.Length;
    }
}
