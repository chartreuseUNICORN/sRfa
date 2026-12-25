using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using sRvt.Capture.Project;

namespace sRvt.Addin;

/// <summary>
/// The project half of Capture Document, in order: choose, read, remove, check, ask where to save,
/// write, report. <see cref="CaptureRunner"/> supplies Revit and the dialogs, and the headless tests
/// supply their own, so they run the same order.
/// </summary>
/// <remarks>
/// <b>When something is to be removed,</b> no dialog repeats a text of the document that could hold it.
/// The suggested file name is always <see cref="NeutralName"/>, because the model's name can hold the
/// client's or the project's whatever was ticked. The report gives the source as the file has it and
/// leaves out the path. A refusal gives counts, and an error its type and call stack but no message,
/// because a message can quote what was being read.
/// </remarks>
internal sealed class ProjectCaptureFlow
{
    public const string NeutralName = "redacted";

    private const string FallbackName = "project";
    private const string WithoutDetails =
        "The details are left out because they can hold what was to be removed. To see them, capture again without the removal.";

    private readonly Func<CaptureChoices?> _choose;
    private readonly Reader _read;
    private readonly Func<string, string?> _askWhereToSave;
    private readonly Action<string, string> _show;
    private readonly string? _temporaryFolder;

    /// <summary>
    /// Reads the document, its nodes into <paramref name="nodes"/>. A non-empty <paramref name="rootFailures"/> means it is
    /// incomplete.
    /// </summary>
    public delegate SpooledCapture Reader(ScopeManifest manifest, NodeSpool nodes, CancellationToken cancellation, out List<string> rootFailures);

    /// <param name="choose">Null when the person cancelled.</param>
    /// <param name="read">See <see cref="Reader"/>.</param>
    /// <param name="askWhereToSave">From the suggested name without its extension to a path, or null when the person cancelled.</param>
    /// <param name="show">Shows an instruction and a text.</param>
    /// <param name="temporaryFolder">Where the spooled nodes and shapes and the checked text go. Null for the user's temporary folder.</param>
    public ProjectCaptureFlow(Func<CaptureChoices?> choose, Reader read, Func<string, string?> askWhereToSave, Action<string, string> show,
        string? temporaryFolder = null)
    {
        _temporaryFolder = temporaryFolder;
        _choose = choose;
        _read = read;
        _askWhereToSave = askWhereToSave;
        _show = show;
    }

    /// <summary>Throws only what <c>choose</c> and <c>show</c> throw.</summary>
    /// <returns>Whether the file was written.</returns>
    public bool Run()
    {
        CaptureChoices? choices = _choose();
        if (choices is null) return false; // cancelled

        if (choices.Problem is { } problem)
        {
            _show("Nothing was captured", problem);
            return false;
        }

        ProjectCaptureAttempt? attempt;
        try
        {
            attempt = Read(choices);
        }
        catch (Exception ex)
        {
            _show("Capture failed", "The project document could not be captured. Nothing was written.\n\n" + Describe(ex, choices));
            return false;
        }

        if (attempt is null)
        {
            _show("Capture stopped — nothing was written",
                $"Reading took longer than {choices.LimitText}. "
                + "Project settings and types alone, or no shapes, take less.");
            return false;
        }

        using (attempt)
            return Finish(attempt, choices);
    }

    private bool Finish(ProjectCaptureAttempt attempt, CaptureChoices choices)
    {
        if (!attempt.Passed)
        {
            _show("Capture incomplete — nothing was written", Refusal(attempt, choices));
            return false;
        }

        string? path;
        try
        {
            path = _askWhereToSave(choices.Remove ? NeutralName : SanitizeFileName(attempt.Capture!.Source));
            if (path is null) return false; // cancelled
            if (EarlierIndex.Delete(path) is { } blocked)
            {
                _show("Nothing was written", blocked);
                return false;
            }

            attempt.Write(path);
        }
        catch (Exception ex)
        {
            _show("Write failed", "Capture succeeded but the file could not be written.\n\n" + Describe(ex, choices));
            return false;
        }

        _show("Captured", Report(attempt, choices, path));
        return true;
    }

    /// <summary>Null when the limit passed first.</summary>
    /// <remarks>
    /// A removal needs the whole graph, and what is to be removed should not reach the disk, so then the nodes and
    /// shapes are kept in memory. Otherwise they go to a file in the temporary folder as they are read (issue 20).
    /// </remarks>
    private ProjectCaptureAttempt? Read(CaptureChoices choices)
    {
        ScopeManifest manifest = choices.ToManifest();
        List<string> rootFailures = new();
        using NodeSpool nodes = choices.Remove ? NodeSpool.InMemory() : NodeSpool.OnDisk(_temporaryFolder);
        SpooledCapture? capture = CaptureLimit.Run(choices.Limit, stop => _read(manifest, nodes, stop, out rootFailures));
        return capture is null ? null : ProjectCaptureAttempt.Create(capture, rootFailures, choices, _temporaryFolder);
    }

    private static string Describe(Exception exception, CaptureChoices choices) =>
        choices.Remove ? WithoutDetails + "\n\n" + ExceptionText.WithoutMessages(exception) : ExceptionText.For(exception);

    private static string Refusal(ProjectCaptureAttempt attempt, CaptureChoices choices)
    {
        var report = new StringBuilder();
        report.AppendLine(
            "The project capture did not pass its checks, so no file was written: a file on disk "
            + "would look complete when it is not.");
        report.AppendLine();

        AppendProblems(report, "root failures  ", attempt.RootFailures, choices.Remove);
        if (attempt.Capture is null)
            report.AppendLine("validator      not run, because the capture is incomplete");
        else
            AppendProblems(report, "validator      ", attempt.Problems, choices.Remove);

        if (choices.Remove)
            report.AppendLine().AppendLine(WithoutDetails);
        return report.ToString();
    }

    private static void AppendProblems(StringBuilder report, string title, List<string> problems, bool onlyCount)
    {
        report.Append(title).Append(Count(problems.Count)).AppendLine(" problem(s)");
        if (onlyCount) return;

        foreach (string problem in problems.Take(20))
            report.Append("  - ").AppendLine(problem);
        if (problems.Count > 20)
            report.Append("  … and ").Append(Count(problems.Count - 20)).AppendLine(" more");
    }

    private static string Report(ProjectCaptureAttempt attempt, CaptureChoices choices, string path)
    {
        CaptureSummary capture = attempt.Capture!;

        var report = new StringBuilder();
        report.AppendLine(choices.Remove ? "Wrote the file where you chose. This report leaves out its path." : "Wrote " + path);
        report.AppendLine();
        report.Append("  kind        ").AppendLine(capture.Kind ?? "<none>");
        report.Append("  source      ").AppendLine(capture.Source ?? "<none>");
        report.Append("  read        ").AppendLine(choices.ScopeText);
        report.Append("  geometry    ").AppendLine(choices.ShapesText);
        if (choices.LimitText is { } limit)
            report.Append("  time limit  ").AppendLine(limit);
        report.Append("  nodes       ").Append(Count(capture.Nodes))
              .Append(" (").Append(Count(capture.Stubs)).AppendLine(" stubs)");
        report.Append("  bytes       ").AppendLine(new FileInfo(path).Length.ToString(CultureInfo.InvariantCulture));
        report.AppendLine();

        if (attempt.Removed is { } removed)
        {
            report.AppendLine("Removed, as a number of fields, blank ones included:");
            foreach (string category in CaptureChoices.AvailableCategories.Where(removed.ByCategory.ContainsKey))
                report.Append("  ").Append(Count(removed.ByCategory[category])).Append("  ").AppendLine(CaptureChoices.Label(category));
            report.Append("  ").Append(Count(removed.Repeats)).AppendLine("  other texts that repeated a removed value");
            foreach (string category in CaptureChoices.AvailableCategories.Where(c => !removed.ByCategory.ContainsKey(c)))
                report.Append("  Not removed: ").AppendLine(CaptureChoices.Label(category));
            report.AppendLine().AppendLine(CaptureChoices.RemovalLimits);
        }
        else
        {
            report.AppendLine("Nothing was removed. The file can hold client names, addresses and file paths.");
        }

        report.AppendLine();
        report.AppendLine("Every root captured and the validator found no problems.");
        report.AppendLine();
        report.Append(Count(capture.Warnings))
              .AppendLine(" capture warning(s); they are in the file's warnings list.");
        return report.ToString();
    }

    /// <summary>Replaces characters a file name cannot hold.</summary>
    private static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return FallbackName;

        var builder = new StringBuilder(name!.Length);
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char c in name!)
            builder.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);

        string result = builder.ToString().Trim();
        return result.Length == 0 ? FallbackName : result;
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);
}
