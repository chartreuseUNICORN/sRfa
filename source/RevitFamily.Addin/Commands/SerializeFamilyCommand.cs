using System;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Nice3point.Revit.Toolkit.External;
using WinForms = System.Windows.Forms;
// System.Windows.Forms.TaskDialog exists on net8.0-windows (R25/R26) but not on net48
// (R22-R24), so the bare name is ambiguous on the newer runtime only. Alias it explicitly
// rather than rely on which usings happen to be in scope.
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace RevitFamily.Addin.Commands;

/// <summary>
/// Serialize the active family document to canonical JSON, then read it back and diff it against
/// what was captured.
/// </summary>
/// <remarks>
/// <para>
/// The round trip is the point. Writing a file only proves <c>RevitFamily.Model</c> loaded; reading
/// it back and comparing exercises the serializer, both legacy readers and
/// <c>RevitFamily.Compare</c> — so a successful run is evidence that <b>both</b> shared assemblies
/// resolved and executed inside Revit's AppDomain, which is the one thing this repository's headless
/// tests cannot establish. The report also names the folder each assembly loaded from, because
/// "they loaded" and "ours loaded" are different claims on net48.
/// </para>
/// <para>
/// This class is the human-facing shell only — a save dialog and a TaskDialog around
/// <see cref="SerializeRunner"/>. The work itself lives there so the unattended path
/// (<see cref="Dev.SerializeHeadlessCommand"/>) cannot drift from this one.
/// </para>
/// <para>
/// Read-only: <see cref="TransactionMode.Manual"/> is declared because Revit requires a mode, not
/// because a transaction is opened. Nothing here modifies the document.
/// </para>
/// </remarks>
[Transaction(TransactionMode.Manual)]
public class SerializeFamilyCommand : ExternalCommand
{
    public override void Execute()
    {
        Document? doc = Application.ActiveUIDocument?.Document;

        if (doc is null)
        {
            Show("No active document", "Open a family document before running Serialize Family.");
            return;
        }

        if (!doc.IsFamilyDocument)
        {
            Show("Not a family document",
                "Serialize Family reads a family (.rfa) document. The active document is a project.");
            return;
        }

        FamilyReference? captured = SerializeRunner.TryCapture(doc, out string? error);
        if (captured is null)
        {
            Show("Capture failed", error ?? "The family document could not be read.");
            return;
        }

        string? path = AskWhereToSave(captured.FamilyName, doc);
        if (path is null) return; // cancelled

        RunOutcome outcome = SerializeRunner.WriteAndReport(captured, path);
        Show(outcome.Instruction, outcome.Report);
    }

    private static string? AskWhereToSave(string? familyName, Document doc)
    {
        string suggested = (string.IsNullOrEmpty(familyName) ? "family" : familyName!) + ".family.json";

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
            Title = "Save canonical family JSON",
            FileName = suggested,
            DefaultExt = "json",
            Filter = "Canonical family JSON (*.json)|*.json|All files (*.*)|*.*",
            OverwritePrompt = true,
            AddExtension = true,
        };

        if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial))
            dialog.InitialDirectory = initial;

        return dialog.ShowDialog() == WinForms.DialogResult.OK ? dialog.FileName : null;
    }

    private static void Show(string instruction, string content)
    {
        new TaskDialog("RevitFamily")
        {
            MainInstruction = instruction,
            MainContent = content,
        }.Show();
    }
}
