using System.Collections.Generic;
using System.IO;
using sRvt.Serialization;

namespace sRvt.Addin;

/// <summary>
/// One project capture, made ready and checked before anything is written. Free of Revit and of
/// dialogs, like <see cref="CaptureChoices"/>.
/// </summary>
/// <remarks>
/// The checks are <see cref="sRvt.Capture.Project.ProjectCaptureRun"/>'s, minus the second capture: no root
/// failures and no validator problems. What was chosen to be removed is removed first, in memory. The
/// validator reads the result as the writer puts it out, without indentation, because an indented full
/// capture is several times the size. <see cref="Write"/> writes that text, so the file can differ from what
/// passed only in white space. The capture as it was read is not kept.
/// </remarks>
internal sealed class ProjectCaptureAttempt
{
    private readonly string? _json;

    private ProjectCaptureAttempt(DocumentCapture? capture, string? json, RedactionCounts? removed,
        List<string> rootFailures, List<string> problems)
    {
        Capture = capture;
        _json = json;
        Removed = removed;
        RootFailures = rootFailures;
        Problems = problems;
    }

    /// <summary>The capture as it is written. Null when the read was incomplete.</summary>
    public DocumentCapture? Capture { get; }

    /// <summary>Null when nothing was to be removed.</summary>
    public RedactionCounts? Removed { get; }

    public List<string> RootFailures { get; }
    public List<string> Problems { get; }
    public bool Passed => Capture is not null && RootFailures.Count == 0 && Problems.Count == 0;

    /// <summary>Throws when the redaction fails; then there is nothing that could be written.</summary>
    public static ProjectCaptureAttempt Create(DocumentCapture capture, List<string> rootFailures, CaptureChoices choices)
    {
        if (rootFailures.Count > 0)
            return new ProjectCaptureAttempt(null, null, null, rootFailures, new List<string>());

        RedactionCounts? removed = null;
        if (choices.Remove)
            capture = CaptureRedactor.Redact(capture, null, choices.Categories, out removed);

        string json = Text(capture);
        List<string> problems = DocumentCaptureValidator.Validate(DocumentCaptureFile.Parse(json), json);
        return new ProjectCaptureAttempt(capture, json, removed, rootFailures, problems);
    }

    /// <summary>
    /// Write the text that was checked to <paramref name="path"/>, zipped if it ends in <c>.gz</c> and indented
    /// if not (<see cref="DocumentCaptureFile.SaveText"/>), creating the directory if needed.
    /// </summary>
    public void Write(string path) => DocumentCaptureFile.SaveText(_json!, path);

    private static string Text(DocumentCapture capture)
    {
        using var bytes = new MemoryStream();
        CanonicalJson.Write(capture, bytes, indented: false);
        bytes.Position = 0;
        using var reader = new StreamReader(bytes);
        return reader.ReadToEnd();
    }
}
