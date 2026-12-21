using System;
using System.Collections.Generic;
using System.IO;
using sRvt.Serialization;

namespace sRvt.Addin;

/// <summary>
/// One project capture, made ready and checked before anything is written. Free of Revit and of
/// dialogs, like <see cref="CaptureChoices"/>.
/// </summary>
/// <remarks>
/// <para>
/// The checks are <see cref="sRvt.Capture.Project.ProjectCaptureRun"/>'s, minus the second capture: no root
/// failures and no validator problems. What was chosen to be removed is removed first, in memory. The
/// validator reads the result as the writer puts it out, without indentation, because an indented full
/// capture is several times the size. <see cref="Write"/> writes those bytes, so the file can differ from what
/// passed only in white space. The capture as it was read is not kept.
/// </para>
/// <para>
/// <b>Memory (issue 20).</b> The checked text is a file in the user's temporary folder, not a string, and the
/// validator reads it an entry at a time. Without a removal the nodes come from a spool on disk, so neither the
/// graph nor the text is held. A removal needs the whole graph, so then it is in memory, and only the text is not.
/// The file is deleted when the attempt is disposed.
/// </para>
/// </remarks>
internal sealed class ProjectCaptureAttempt : IDisposable
{
    /// <summary>The name of a checked text: a prefix no other file has, so that a leftover can be told apart.</summary>
    internal const string CheckedPrefix = "sRvt-checked-";

    /// <summary>How old a leftover checked text is before a later capture deletes it.</summary>
    internal static readonly TimeSpan LeftoverAge = TimeSpan.FromDays(1);

    private string? _checked;

    private ProjectCaptureAttempt(CaptureSummary? capture, string? checkedPath, RedactionCounts? removed,
        List<string> rootFailures, List<string> problems)
    {
        Capture = capture;
        _checked = checkedPath;
        Removed = removed;
        RootFailures = rootFailures;
        Problems = problems;
    }

    /// <summary>What the report says of the capture as it is written. Null when the read was incomplete.</summary>
    public CaptureSummary? Capture { get; }

    /// <summary>Null when nothing was to be removed.</summary>
    public RedactionCounts? Removed { get; }

    public List<string> RootFailures { get; }
    public List<string> Problems { get; }
    public bool Passed => Capture is not null && RootFailures.Count == 0 && Problems.Count == 0;

    /// <summary>Throws when the redaction fails; then there is nothing that could be written.</summary>
    /// <param name="capture">Disposed here, whatever happens.</param>
    /// <param name="rootFailures">As the reader gave them.</param>
    /// <param name="choices">What to remove.</param>
    /// <param name="temporaryFolder">Where the checked text goes. Null for the user's temporary folder.</param>
    public static ProjectCaptureAttempt Create(SpooledCapture capture, List<string> rootFailures, CaptureChoices choices,
        string? temporaryFolder = null)
    {
        string folder = temporaryFolder ?? Path.GetTempPath();
        string? checkedPath = null;
        try
        {
            using (capture)
            {
                if (rootFailures.Count > 0)
                    return new ProjectCaptureAttempt(null, null, null, rootFailures, new List<string>());

                DeleteLeftovers(folder, DateTime.UtcNow);
                checkedPath = Path.Combine(folder, CheckedPrefix + Guid.NewGuid().ToString("N") + ".json");
                RedactionCounts? removed = null;
                CaptureSummary summary;
                if (choices.Remove)
                {
                    DocumentCapture redacted = CaptureRedactor.Redact(capture.ToCapture(), null, choices.Categories, out removed);
                    capture.Dispose();
                    summary = CaptureSummary.Of(redacted);
                    WriteChecked(checkedPath, stream => CanonicalJson.Write(redacted, stream, indented: false));
                }
                else
                {
                    summary = CaptureSummary.Of(capture);
                    WriteChecked(checkedPath, stream => capture.Write(stream, indented: false));
                }

                capture.Dispose();
                List<string> problems = DocumentCaptureValidator.ValidateFile(checkedPath);
                return new ProjectCaptureAttempt(summary, checkedPath, removed, rootFailures, problems);
            }
        }
        catch
        {
            Delete(checkedPath);
            throw;
        }
    }

    /// <summary>
    /// Write the bytes that were checked to <paramref name="path"/>, zipped if it ends in <c>.gz</c> and indented
    /// if not (<see cref="DocumentCaptureFile.SaveFile"/>), creating the directory if needed.
    /// </summary>
    public void Write(string path) =>
        DocumentCaptureFile.SaveFile(_checked ?? throw new InvalidOperationException("There is nothing checked to write."), path);

    public void Dispose()
    {
        Delete(_checked);
        _checked = null;
    }

    /// <summary>
    /// Delete the checked texts of earlier captures in <paramref name="folder"/> older than <see cref="LeftoverAge"/>.
    /// </summary>
    /// <remarks>
    /// The text is opened again to be checked and written, so it cannot be deleted on close as the node spool is. Every
    /// path through an attempt deletes it, but a process that is killed leaves it, and it is the whole capture. One that
    /// is younger may belong to a capture still running in another Revit.
    /// </remarks>
    internal static void DeleteLeftovers(string folder, DateTime utcNow)
    {
        string[] leftovers;
        try
        {
            leftovers = Directory.GetFiles(folder, CheckedPrefix + "*.json");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (string leftover in leftovers)
        {
            try
            {
                if (utcNow - File.GetLastWriteTimeUtc(leftover) > LeftoverAge)
                    File.Delete(leftover);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // One in use is not a leftover; the next capture tries again.
            }
        }
    }

    private static void WriteChecked(string path, Action<Stream> write)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        write(file);
    }

    private static void Delete(string? path)
    {
        if (path is null) return;
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: the temporary folder is the system's to clear.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>What the report of a capture says of it, without holding it.</summary>
internal sealed class CaptureSummary
{
    private CaptureSummary(string? kind, string? source, int nodes, int stubs, int warnings)
    {
        Kind = kind;
        Source = source;
        Nodes = nodes;
        Stubs = stubs;
        Warnings = warnings;
    }

    public string? Kind { get; }
    public string? Source { get; }
    public int Nodes { get; }
    public int Stubs { get; }
    public int Warnings { get; }

    public static CaptureSummary Of(DocumentCapture capture)
    {
        int stubs = 0;
        foreach (Node node in capture.Nodes.Values)
        {
            if (node.Stub == true) stubs++;
        }

        return new CaptureSummary(capture.Kind, capture.Source, capture.Nodes.Count, stubs, capture.Warnings.Count);
    }

    public static CaptureSummary Of(SpooledCapture capture) => new(capture.Envelope.Kind, capture.Envelope.Source,
        capture.Nodes.Count, capture.Nodes.StubCount, capture.Envelope.Warnings.Count);
}
