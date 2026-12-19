using System.Collections.Generic;
using System.IO;
using System.Text;
using sRvt.Serialization;

namespace sRvt.Addin;

/// <summary>
/// One project capture, made ready and checked before anything is written. Free of Revit and of
/// dialogs, like <see cref="CaptureChoices"/>.
/// </summary>
/// <remarks>
/// The checks are <see cref="sRvt.Capture.Project.ProjectCaptureRun"/>'s, minus the second capture: no root
/// failures and no validator problems. What was chosen to be removed is removed first, in memory. The
/// result is serialized once and the validator reads those exact characters; <see cref="Write"/> writes
/// the same string, so the file on disk is the text that passed. The capture as it was read is not kept.
/// </remarks>
internal sealed class ProjectCaptureAttempt
{
    private ProjectCaptureAttempt(DocumentCapture? capture, string json, RedactionCounts? removed,
        List<string> rootFailures, List<string> problems)
    {
        Capture = capture;
        Json = json;
        Removed = removed;
        RootFailures = rootFailures;
        Problems = problems;
    }

    /// <summary>The capture as it is written. Null when the read was incomplete.</summary>
    public DocumentCapture? Capture { get; }

    /// <summary>The canonical JSON of <see cref="Capture"/>, as validated and as written.</summary>
    public string Json { get; }

    /// <summary>Null when nothing was to be removed.</summary>
    public RedactionCounts? Removed { get; }

    public List<string> RootFailures { get; }
    public List<string> Problems { get; }
    public bool Passed => Capture is not null && RootFailures.Count == 0 && Problems.Count == 0;

    /// <summary>Throws when the redaction fails; then there is nothing that could be written.</summary>
    public static ProjectCaptureAttempt Create(DocumentCapture capture, List<string> rootFailures, CaptureChoices choices)
    {
        if (rootFailures.Count > 0)
            return new ProjectCaptureAttempt(null, "", null, rootFailures, new List<string>());

        RedactionCounts? removed = null;
        if (choices.Remove)
            capture = CaptureRedactor.Redact(capture, null, choices.Categories, out removed);

        string json = CanonicalJson.Serialize(capture);
        List<string> problems = DocumentCaptureValidator.Validate(DocumentCaptureFile.Parse(json), json);
        return new ProjectCaptureAttempt(capture, json, removed, rootFailures, problems);
    }

    /// <summary>
    /// Write <see cref="Json"/> to <paramref name="path"/> as UTF-8 without a byte-order mark — the
    /// encoding <see cref="DocumentCaptureFile.Write"/> uses — creating the directory if needed.
    /// </summary>
    public void Write(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(path, Json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
