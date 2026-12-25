using sRvt.Serialization;

namespace sRvt.Cli;

/// <summary>
/// Routes a file to the project-capture reader when its top-level <c>kind</c> says so, and
/// otherwise leaves it to <see cref="FamilyFile"/> untouched.
/// </summary>
/// <remarks>
/// A document with no <c>kind</c> is a family document (every family file written before
/// captures existed has none), so family behaviour — output, messages, exit codes — is exactly
/// what it was. The file is read twice on the family path; that is the price of not touching
/// <see cref="FamilyFile"/>.
/// </remarks>
internal static class CaptureFile
{
    /// <summary>
    /// True and the capture (plus the text it came from, for duplicate-key validation) when the
    /// file declares a <c>kind</c>; false when it is a family document.
    /// </summary>
    /// <exception cref="FileNotFoundException">The path does not exist (same message as <see cref="FamilyFile"/>).</exception>
    /// <exception cref="System.Text.Json.JsonException">The file is not JSON, or <c>kind</c> is not a string.</exception>
    public static bool TryRead(string path, out DocumentCapture capture, out string json)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"No such file: {path}", path);

        json = CanonicalJson.ReadText(path);
        if (DocumentCaptureFile.DetectKind(json) is null)
        {
            capture = null!;
            return false;
        }

        capture = DocumentCaptureFile.Parse(json);
        return true;
    }

    /// <summary>
    /// True and the text when the file declares a <c>kind</c>, without reading it as a capture: for a caller that
    /// reports what is wrong with it rather than refusing it.
    /// </summary>
    /// <exception cref="FileNotFoundException">As <see cref="TryRead"/>.</exception>
    /// <exception cref="System.Text.Json.JsonException">As <see cref="TryRead"/>.</exception>
    public static bool TryReadText(string path, out string json)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"No such file: {path}", path);

        json = CanonicalJson.ReadText(path);
        return DocumentCaptureFile.DetectKind(json) is not null;
    }
}
