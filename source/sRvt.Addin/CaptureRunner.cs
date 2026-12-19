using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using sRvt.Capture.Project;
using WinForms = System.Windows.Forms;
// System.Windows.Forms.TaskDialog exists on net8.0-windows (R25/R26) but not on net48
// (R22-R24), so the bare name is ambiguous on the newer runtime only. Alias it explicitly
// rather than rely on which usings happen to be in scope.
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace sRvt.Addin;

/// <summary>
/// The human-facing half of Capture Document: the save dialog, the output path and the report
/// dialog, for both kinds of document. The document decides the path.
/// </summary>
/// <remarks>
/// <para>
/// <b>Family</b> documents go through <see cref="SerializeRunner"/> exactly as Serialize Family
/// did — same capture call, same write call, same arguments — so the bytes written are unchanged
/// and the unattended <see cref="Dev.SerializeHeadlessCommand"/> still measures the same work.
/// </para>
/// <para>
/// <b>Project</b> documents go through <see cref="ProjectCapture"/> and are written as a
/// <see cref="DocumentCapture"/> (<c>kind: "project"</c>) to <c>&lt;name&gt;.project.json</c>.
/// The capture (<see cref="ProjectCaptureAttempt"/>) is checked the way <see cref="ProjectCaptureRun"/>
/// checks it — no root failures, no validator problems — <b>before</b> the user is asked where to
/// save, and a capture that fails is reported instead of written: an incomplete file on disk looks
/// exactly like a complete one.
/// </para>
/// <para>
/// One runner for both paths keeps the two commands' UI code from forking.
/// </para>
/// </remarks>
internal static class CaptureRunner
{
    private const string FamilyExtension = ".family.json";
    private const string ProjectExtension = ".project.json";

    /// <summary>Capture <paramref name="doc"/>, ask where to save it, write it and report. Never throws.</summary>
    public static void Run(Document? doc)
    {
        if (doc is null)
        {
            Show("No active document", "Open a family or project document before running Capture Document.");
            return;
        }

        try
        {
            if (doc.IsFamilyDocument)
                RunFamily(doc);
            else
                RunProject(doc);
        }
        catch (Exception ex)
        {
            // Both paths catch their own expected failures; this is the backstop that keeps an
            // unexpected one from escaping into Revit's generic "command failed" dialog.
            Show("Capture failed", "The capture threw unexpectedly.\n\n" + ExceptionText.For(ex));
        }
    }

    private static void RunFamily(Document doc)
    {
        FamilyReference? captured = SerializeRunner.TryCapture(doc, out string? error);
        if (captured is null)
        {
            Show("Capture failed", error ?? "The family document could not be read.");
            return;
        }

        string? path = AskWhereToSave(
            captured.FamilyName, "family", FamilyExtension, doc,
            "Save canonical family JSON",
            "Canonical family JSON (*.json)|*.json|All files (*.*)|*.*");
        if (path is null) return; // cancelled

        RunOutcome outcome = SerializeRunner.WriteAndReport(captured, path);
        Show(outcome.Instruction, outcome.Report);
    }

    private static void RunProject(Document doc)
    {
        ProjectCaptureAttempt attempt;
        try
        {
            attempt = ProjectCaptureAttempt.Run(doc);
        }
        catch (Exception ex)
        {
            Show("Capture failed", "The project document could not be captured. Nothing was written.\n\n" + ExceptionText.For(ex));
            return;
        }

        if (!attempt.Passed)
        {
            Show("Capture incomplete — nothing was written", BuildRefusal(attempt.RootFailures, attempt.Problems));
            return;
        }

        string? path = AskWhereToSave(
            SanitizeFileName(attempt.Capture.Source, "project"), "project", ProjectExtension, doc,
            "Save project capture JSON",
            "Project capture JSON (*.json)|*.json|All files (*.*)|*.*");
        if (path is null) return; // cancelled

        try
        {
            attempt.Write(path);
        }
        catch (Exception ex)
        {
            Show("Write failed", "Capture succeeded but the file could not be written.\n\n" + ExceptionText.For(ex));
            return;
        }

        Show("Captured", BuildProjectReport(attempt.Capture, path, attempt.Json));
    }

    private static string BuildRefusal(List<string> rootFailures, List<string> problems)
    {
        var report = new StringBuilder();
        report.AppendLine(
            "The project capture did not pass its checks, so no file was written: a file on disk "
            + "would look complete when it is not.");
        report.AppendLine();

        report.Append("root failures  ").AppendLine(Count(rootFailures.Count));
        foreach (string failure in rootFailures.Take(20))
            report.Append("  - ").AppendLine(failure);

        report.Append("validator      ").Append(Count(problems.Count)).AppendLine(" problem(s)");
        foreach (string problem in problems.Take(20))
            report.Append("  - ").AppendLine(problem);
        if (problems.Count > 20)
            report.Append("  … and ").Append(Count(problems.Count - 20)).AppendLine(" more");

        return report.ToString();
    }

    private static string BuildProjectReport(DocumentCapture capture, string path, string json)
    {
        int stubs = capture.Nodes.Values.Count(node => node.Stub == true);

        var report = new StringBuilder();
        report.Append("Wrote ").AppendLine(path);
        report.AppendLine();
        report.Append("  kind        ").AppendLine(capture.Kind ?? "<none>");
        report.Append("  source      ").AppendLine(capture.Source ?? "<none>");
        report.Append("  nodes       ").Append(Count(capture.Nodes.Count))
              .Append(" (").Append(Count(stubs)).AppendLine(" stubs)");
        report.Append("  bytes       ").AppendLine(Count(new UTF8Encoding(false).GetByteCount(json)));
        report.AppendLine();
        report.AppendLine("Every root captured and the validator found no problems.");
        report.AppendLine();
        report.Append(Count(capture.Warnings.Count))
              .AppendLine(" capture warning(s); they are in the file's warnings list.");
        return report.ToString();
    }

    private static string? AskWhereToSave(string? name, string fallbackName, string extension, Document doc,
        string title, string filter)
    {
        string suggested = (string.IsNullOrEmpty(name) ? fallbackName : name!) + extension;

        string? initial = null;
        try
        {
            if (!string.IsNullOrEmpty(doc.PathName))
                initial = Path.GetDirectoryName(doc.PathName);
        }
        catch
        {
            // An unsaved document has no directory to start from; the dialog picks its own.
        }

        using var dialog = new WinForms.SaveFileDialog
        {
            Title = title,
            FileName = suggested,
            DefaultExt = "json",
            Filter = filter,
            OverwritePrompt = true,
            AddExtension = true,
        };

        if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial))
            dialog.InitialDirectory = initial;

        return dialog.ShowDialog() == WinForms.DialogResult.OK ? dialog.FileName : null;
    }

    /// <summary>
    /// Replaces characters a file name cannot hold in a project's suggested file name. The family
    /// path does not use it, so its suggested name stays exactly what Serialize Family offered.
    /// </summary>
    private static string SanitizeFileName(string? name, string fallback)
    {
        if (string.IsNullOrEmpty(name)) return fallback;

        var builder = new StringBuilder(name!.Length);
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char c in name!)
            builder.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);

        string result = builder.ToString().Trim();
        return result.Length == 0 ? fallback : result;
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static void Show(string instruction, string content)
    {
        new TaskDialog("sRvt")
        {
            MainInstruction = instruction,
            MainContent = content,
        }.Show();
    }
}
