using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using sRvt.Capture;
using sRvt.Capture.Project;
using WinForms = System.Windows.Forms;
// System.Windows.Forms has one too, in the implicit usings.
using Application = Autodesk.Revit.ApplicationServices.Application;

namespace sRvt.Addin;

/// <summary>
/// Capture Document without a document: asks for a folder, opens each family and project in it unseen, captures it as the
/// button does for an open one, and closes it without saving.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="FolderCapturePlan"/> finds the files and <see cref="FolderCaptureRun"/> has the order and the report. Projects go
/// through <see cref="ProjectCaptureFlow"/>, so they pass the same checks as an open one. <see cref="CaptureOptionsDialog"/>
/// asks once what to read, for all of them.
/// </para>
/// <para>
/// <b>A workshared project is opened detached,</b> so that neither its central model nor the people working in it are touched.
/// </para>
/// <para>
/// <b>Dialogs of Revit are answered</b> while files are read, and warnings are dismissed, because one would hold up
/// everything after it. Both are named in the report. The subscriptions end with the run, so Revit never answers the
/// person's own dialogs.
/// </para>
/// </remarks>
internal static class FolderCaptureRunner
{
    /// <summary>What was asked for last in this session.</summary>
    private static FolderCaptureRequest _last = new();

    /// <summary>May throw; <see cref="CaptureRunner"/> reports it.</summary>
    /// <param name="application">Revit.</param>
    /// <param name="show">Shows an instruction and a text.</param>
    public static void Run(UIApplication application, Action<string, string> show)
    {
        if (FolderCaptureDialog.Ask(_last) is not { } request) return; // cancelled
        _last = request;

        WinForms.Cursor.Current = WinForms.Cursors.WaitCursor;
        FolderCapturePlan plan = FolderCapturePlan.Find(request);
        WinForms.Cursor.Current = WinForms.Cursors.Default;
        if (plan.Files.Count == 0)
        {
            show("Nothing to capture", new FolderCaptureRun(plan, false, _ => throw new InvalidOperationException()).ShortReport);
            return;
        }

        bool keep = false;
        if (plan.Existing.Count is > 0 and var existing)
        {
            switch (WinForms.MessageBox.Show(
                        $"The destination already has captures of {existing:N0} of the {plan.Files.Count:N0} files.\n\nDo you want to replace them? "
                        + "No keeps them and captures only the other files.", "sRvt",
                        WinForms.MessageBoxButtons.YesNoCancel, WinForms.MessageBoxIcon.Warning, WinForms.MessageBoxDefaultButton.Button2))
            {
                case WinForms.DialogResult.Yes: break;
                case WinForms.DialogResult.No: keep = true; break;
                default: return;
            }
        }

        var start = new CaptureChoices { Folder = true, Projects = plan.Files.Any(f => f.IsProject), Families = plan.Files.Any(f => !f.IsProject) };
        if (!start.Projects)
            CaptureRunner.ForFamilies(start);
        if (CaptureOptionsDialog.Ask(start, InventoryReader.WithoutModel) is not { } choices) return; // cancelled

        var answered = new List<string>();
        EventHandler<DialogBoxShowingEventArgs> answer = (_, e) =>
        {
            // OK, or else Cancel, or else Close. A dialog that takes none of them stays open for the person.
            if (e.OverrideResult(1) || e.OverrideResult(2) || e.OverrideResult(8))
                answered.Add(string.IsNullOrEmpty(e.DialogId) ? "a dialog without a name" : e.DialogId);
        };
        EventHandler<FailuresProcessingEventArgs> dismiss = (_, e) =>
        {
            FailuresAccessor failures = e.GetFailuresAccessor();
            foreach (FailureMessageAccessor failure in failures.GetFailureMessages(FailureSeverity.Warning))
                answered.Add("warning: " + failure.GetDescriptionText());
            failures.DeleteAllWarnings();
        };

        var run = new FolderCaptureRun(plan, keep, file =>
        {
            answered.Clear();
            return Capture(application.Application, file, choices, answered);
        }, $"Read: {choices.ScopeText}\nGeometry: {choices.ShapesText}");
        application.DialogBoxShowing += answer;
        application.Application.FailuresProcessing += dismiss;
        try
        {
            FolderCaptureProgress.Run(run);
        }
        finally
        {
            application.Application.FailuresProcessing -= dismiss;
            application.DialogBoxShowing -= answer;
        }

        string where = run.WriteReport();
        show(run.Instruction, run.ShortReport + Environment.NewLine + where);
    }

    /// <param name="application">Revit.</param>
    /// <param name="file">What to capture.</param>
    /// <param name="choices">What to read, for all files.</param>
    /// <param name="answered">Gets a line for each dialog and warning while this runs.</param>
    private static FolderCaptureResult Capture(Application application, FolderCaptureFile file, CaptureChoices choices, List<string> answered)
    {
        // Opening it again would give the person's own document, and closing that would take it from them.
        if (IsOpen(application, file.Path))
            return new FolderCaptureResult(FolderCaptureOutcome.Skipped, "it is open in Revit");

        var notes = new List<string>();
        using var options = new OpenOptions();
        if (ReadInfo(file.Path) is { } info)
        {
            using (info)
            {
                if (info.IsSavedInLaterVersion)
                    return new FolderCaptureResult(FolderCaptureOutcome.Skipped, $"it was saved in a later Revit ({info.Format})");
                if (!info.IsSavedInCurrentVersion)
                    notes.Add($"saved in Revit {info.Format} and upgraded in memory only");
                if (info.IsWorkshared)
                {
                    options.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
                    options.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.OpenAllWorksets));
                }
            }
        }

        (FolderCaptureOutcome Outcome, string? Problem) result;
        Document? document = null;
        try
        {
            document = application.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(file.Path), options);
            result = Capture(document, file.Target, choices);
        }
        catch (Exception ex)
        {
            result = (FolderCaptureOutcome.Failed, ExceptionText.For(ex));
        }
        finally
        {
            try
            {
                if (document is not null && !document.Close(false))
                    notes.Add("Revit did not close it");
            }
            catch (Exception ex)
            {
                notes.Add("Revit did not close it: " + ex.Message);
            }
        }

        notes.AddRange(answered.GroupBy(a => a).Select(a => "answered for you: " + a.Key + (a.Count() > 1 ? $" ({a.Count()} times)" : "")));
        if (result.Problem is { } problem)
            notes.Insert(0, problem);
        return new FolderCaptureResult(result.Outcome, notes.Count == 0 ? null : string.Join("\n", notes));
    }

    private static (FolderCaptureOutcome, string?) Capture(Document document, string target, CaptureChoices all)
    {
        bool family = document.IsFamilyDocument;
        ModelInventory? inventory = !all.Narrowed ? null : InventoryReader.Read(document, null, family ? FamilyDocumentReader.Reads : null);
        CaptureChoices choices = all.For(family, family ? 0 : ProjectCapture.CountElements(document), inventory);
        // The choices themselves were checked in the dialog, so this is a query that finds nothing in this file.
        if (choices.Problem is { } problem)
            return (FolderCaptureOutcome.Skipped, problem);

        return family ? CaptureFamily(document, target, choices) : CaptureProject(document, target, choices);
    }

    private static (FolderCaptureOutcome, string?) CaptureFamily(Document document, string target, CaptureChoices choices)
    {
        if (SerializeRunner.TryCapture(document, choices.ToFamilyScope(), out string? error) is not { } captured)
            return (FolderCaptureOutcome.Failed, error ?? "The family document could not be read.");

        RunOutcome outcome = SerializeRunner.WriteAndReport(captured, target);
        return outcome.Ok && outcome.Verified ? (FolderCaptureOutcome.Captured, null) : (FolderCaptureOutcome.Failed, outcome.Instruction + "\n" + outcome.Report);
    }

    private static (FolderCaptureOutcome, string?) CaptureProject(Document document, string target, CaptureChoices choices)
    {
        string? shown = null;
        bool written = new ProjectCaptureFlow(
            () => choices,
            (ScopeManifest manifest, NodeSpool nodes, CancellationToken cancellation, out List<string> rootFailures) =>
                ProjectCapture.Capture(document, manifest, CaptureRunner.UtcNowInSeconds(), nodes, null, out _, out rootFailures, cancellation),
            _ => target,
            (instruction, content) => shown = instruction + "\n" + content).Run();
        return written ? (FolderCaptureOutcome.Captured, null) : (FolderCaptureOutcome.Failed, shown);
    }

    /// <summary>Null for a file that is too old or too new to have it. Opening it says what is wrong, if anything.</summary>
    private static BasicFileInfo? ReadInfo(string path)
    {
        try
        {
            return BasicFileInfo.Extract(path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool IsOpen(Application application, string path)
    {
        foreach (Document open in application.Documents)
        {
            if (string.Equals(open.PathName, path, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
