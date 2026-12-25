using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using sRvt.Capture;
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
/// did, after the same choices as for a project. With those it starts with, the bytes written are unchanged
/// and the unattended <see cref="Dev.SerializeHeadlessCommand"/> still measures the same work.
/// </para>
/// <para>
/// <b>Project</b> documents go through <see cref="ProjectCapture"/> and are written as a
/// <see cref="DocumentCapture"/> (<c>kind: "project"</c>) to <c>&lt;name&gt;.project.json.gz</c>, or
/// unzipped and indented to <c>&lt;name&gt;.project.json</c>.
/// <see cref="ProjectCaptureFlow"/> has the order of the steps. The person chooses first what goes in
/// (<see cref="CaptureOptionsDialog"/>), for a family too, but its format has no redaction.
/// The capture (<see cref="ProjectCaptureAttempt"/>) is checked the way <see cref="ProjectCaptureRun"/>
/// checks it — no root failures, no validator problems — <b>before</b> the user is asked where to
/// save, and a capture that fails is reported instead of written: an incomplete file on disk looks
/// exactly like a complete one.
/// </para>
/// <para>
/// Without an open document <see cref="FolderCaptureRunner"/> captures a folder of files instead.
/// </para>
/// <para>
/// One runner for both paths keeps the two commands' UI code from forking.
/// </para>
/// </remarks>
internal static class CaptureRunner
{
    private const string FamilyExtension = ".family.json";

    /// <summary>Capture the active document, or a folder when there is none, and report. Never throws.</summary>
    public static void Run(UIApplication application)
    {
        try
        {
            Document? doc = application.ActiveUIDocument?.Document;
            if (doc is null)
                FolderCaptureRunner.Run(application, Show);
            else if (doc.IsFamilyDocument)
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
        CaptureChoices? choices = CaptureOptionsDialog.Ask(ForFamilies(new CaptureChoices()),
            () => InventoryReader.Read(doc, doc.ActiveView, FamilyDocumentReader.Reads));
        if (choices is null) return; // cancelled

        FamilyReference? captured = SerializeRunner.TryCapture(doc, choices.ToFamilyScope(), out string? error);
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
        Show(outcome.Instruction, $"Read: {choices.ScopeText}\nGeometry: {choices.ShapesText}\n\n{outcome.Report}");
    }

    /// <summary>
    /// What the choices for families alone start with. They test each shape, as every family capture did before there was a choice.
    /// </summary>
    internal static CaptureChoices ForFamilies(CaptureChoices choices)
    {
        choices.Projects = false;
        choices.Families = true;
        choices.TestRebuild = true;
        return choices;
    }

    private static void RunProject(Document doc) =>
        new ProjectCaptureFlow(
            () => CaptureOptionsDialog.Ask(new CaptureChoices { Elements = ProjectCapture.CountElements(doc) }, () => InventoryReader.Read(doc, doc.ActiveView)),
            (ScopeManifest manifest, NodeSpool nodes, CancellationToken cancellation, out List<string> rootFailures) =>
                ProjectCapture.Capture(doc, manifest, UtcNowInSeconds(), nodes, null, out _, out rootFailures, cancellation),
            suggested => AskWhereToSaveProject(suggested, doc),
            Show).Run();

    internal static DateTime UtcNowInSeconds()
    {
        DateTime now = DateTime.UtcNow;
        return new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }

    private static string? AskWhereToSave(string? name, string fallbackName, string extension, Document doc,
        string title, string filter)
    {
        using var dialog = new WinForms.SaveFileDialog
        {
            Title = title,
            FileName = (string.IsNullOrEmpty(name) ? fallbackName : name!) + extension,
            DefaultExt = "json",
            Filter = filter,
            OverwritePrompt = true,
            AddExtension = true,
        };
        return Ask(dialog, doc) ? dialog.FileName : null;
    }

    /// <summary>
    /// <see cref="ProjectFileName"/> sets the extension, so the dialog must not, and the question before an
    /// overwrite has to be about the name that comes out of it.
    /// </summary>
    private static string? AskWhereToSaveProject(string name, Document doc)
    {
        using var dialog = new WinForms.SaveFileDialog
        {
            Title = "Save project capture",
            FileName = name + ProjectFileName.Extension,
            Filter = ProjectFileName.Filter,
            OverwritePrompt = false,
            AddExtension = false,
        };
        dialog.FileOk += (_, e) =>
        {
            string path = ProjectFileName.For(dialog.FileName, dialog.FilterIndex);
            e.Cancel = File.Exists(path) && WinForms.MessageBox.Show(
                $"{Path.GetFileName(path)} already exists.\nDo you want to replace it?", dialog.Title,
                WinForms.MessageBoxButtons.YesNo, WinForms.MessageBoxIcon.Warning,
                WinForms.MessageBoxDefaultButton.Button2) != WinForms.DialogResult.Yes;
        };
        return Ask(dialog, doc) ? ProjectFileName.For(dialog.FileName, dialog.FilterIndex) : null;
    }

    /// <summary>Show the dialog, starting in the folder of the document. False when the person cancelled.</summary>
    private static bool Ask(WinForms.SaveFileDialog dialog, Document doc)
    {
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

        if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial))
            dialog.InitialDirectory = initial;

        return dialog.ShowDialog() == WinForms.DialogResult.OK;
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
