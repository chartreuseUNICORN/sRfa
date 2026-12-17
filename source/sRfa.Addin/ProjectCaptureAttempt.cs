using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.Revit.DB;
using sRfa.Capture.Project;
using sRfa.Serialization;

namespace sRfa.Addin;

/// <summary>
/// One project capture, checked before anything is written: the dialog-free half of the project
/// path of <see cref="CaptureRunner"/>, the way <see cref="SerializeRunner"/> is for families.
/// </summary>
/// <remarks>
/// The checks are <see cref="ProjectCaptureRun"/>'s, minus the second capture: no root failures and
/// no validator problems. The capture is serialized once and the validator reads those exact
/// characters; <see cref="Write"/> writes the same string, so the file on disk is the text that
/// passed.
/// </remarks>
internal sealed class ProjectCaptureAttempt
{
    private ProjectCaptureAttempt(DocumentCapture capture, string json, List<string> rootFailures,
        List<string> problems)
    {
        Capture = capture;
        Json = json;
        RootFailures = rootFailures;
        Problems = problems;
    }

    public DocumentCapture Capture { get; }

    /// <summary>The canonical JSON of <see cref="Capture"/>, as validated and as written.</summary>
    public string Json { get; }

    public List<string> RootFailures { get; }
    public List<string> Problems { get; }
    public bool Passed => RootFailures.Count == 0 && Problems.Count == 0;

    /// <summary>Capture <paramref name="doc"/> with the checked-in manifest and check it. Throws on capture failure.</summary>
    public static ProjectCaptureAttempt Run(Document doc)
    {
        // Second precision, as ProjectCaptureRun takes it.
        DateTime now = DateTime.UtcNow;
        var capturedUtc = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second,
            DateTimeKind.Utc);

        DocumentCapture capture = ProjectCapture.Capture(doc, ScopeManifest.LoadDefault(), capturedUtc,
            out _, out List<string> rootFailures);

        string json = CanonicalJson.Serialize(capture);
        List<string> problems = DocumentCaptureValidator.Validate(DocumentCaptureFile.Parse(json), json);

        return new ProjectCaptureAttempt(capture, json, rootFailures, problems);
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
