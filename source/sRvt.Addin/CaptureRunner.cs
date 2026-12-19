using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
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
/// <see cref="ProjectCaptureFlow"/> has the order of the steps. The person chooses first what goes in
/// (<see cref="CaptureOptionsDialog"/>); a family has no such choice, because its format has no redaction.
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

    private static void RunProject(Document doc) =>
        new ProjectCaptureFlow(
            CaptureOptionsDialog.Ask,
            (ScopeManifest manifest, CancellationToken cancellation, out List<string> rootFailures) =>
                ProjectCapture.Capture(doc, manifest, UtcNowInSeconds(), out _, out rootFailures, cancellation),
            suggested => AskWhereToSave(
                suggested, suggested, ProjectExtension, doc,
                "Save project capture JSON",
                "Project capture JSON (*.json)|*.json|All files (*.*)|*.*"),
            Show).Run();

    private static DateTime UtcNowInSeconds()
    {
        DateTime now = DateTime.UtcNow;
        return new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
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

    private static void Show(string instruction, string content)
    {
        new TaskDialog("sRvt")
        {
            MainInstruction = instruction,
            MainContent = content,
        }.Show();
    }
}
