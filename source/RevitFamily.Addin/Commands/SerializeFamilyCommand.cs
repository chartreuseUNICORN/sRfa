using System;
using System.Globalization;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Nice3point.Revit.Toolkit.External;
using RevitFamily.Compare;
using RevitFamily.Legacy;
using RevitFamily.Serialization;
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
/// resolved and executed inside Revit's AppDomain, which is the one thing this repository's 346
/// headless tests cannot establish.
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

        FamilyReference captured;
        try
        {
            captured = FamilyDocumentReader.Read(doc);
        }
        catch (Exception ex)
        {
            Show("Capture failed", "The family document could not be read.\n\n" + ex);
            return;
        }

        string? path = AskWhereToSave(captured.FamilyName, doc);
        if (path is null) return; // cancelled

        try
        {
            CanonicalJson.WriteFile(captured, path);
        }
        catch (Exception ex)
        {
            Show("Write failed", "Capture succeeded but the file could not be written.\n\n" + ex);
            return;
        }

        Show("Serialized", BuildReport(captured, path));
    }

    /// <summary>
    /// Re-read the file just written and diff it against the in-memory capture. Any difference is
    /// a real defect — the same model serialized and deserialized must compare equal.
    /// </summary>
    private static string BuildReport(FamilyReference captured, string path)
    {
        var report = new StringBuilder();
        report.Append("Wrote ").AppendLine(path);
        report.AppendLine();
        report.Append("  parameters  ").AppendLine(Count(captured.Parameters.Count));
        report.Append("  types       ").AppendLine(Count(captured.Types.Count));
        report.Append("  connectors  ").AppendLine(Count(captured.Elements.Count));
        report.AppendLine();

        try
        {
            FamilyReference reread = FamRefReader.ReadFile(path);
            FamilyDiffResult diff = FamilyDiffEngine.Compare(captured, reread);

            report.AppendLine(diff.HasChanges
                ? "ROUND TRIP FAILED — the file does not read back as what was captured:"
                : "Round trip verified: the file reads back identical to what was captured.");

            if (diff.HasChanges)
            {
                report.AppendLine();
                report.AppendLine(Truncate(diff.ToDisplayText(), 1500));
            }
            else
            {
                report.AppendLine(
                    "RevitFamily.Model and RevitFamily.Compare both loaded and ran in this Revit "
                    + "session.");
            }
        }
        catch (Exception ex)
        {
            // Distinguished from a diff failure on purpose: an exception here most likely means an
            // assembly failed to resolve, which is exactly the condition this add-in exists to
            // surface.
            report.AppendLine("ROUND TRIP THREW — the file was written but could not be read back:");
            report.AppendLine();
            report.AppendLine(Truncate(ex.ToString(), 1500));
        }

        if (captured.Warnings.Count > 0)
        {
            report.AppendLine();
            report.Append(Count(captured.Warnings.Count)).AppendLine(" capture warning(s):");
            foreach (string warning in captured.Warnings)
                report.Append("  - ").AppendLine(warning);
        }

        return report.ToString();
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

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text.Substring(0, max) + "\n… (truncated)";

    private static void Show(string instruction, string content)
    {
        new TaskDialog("RevitFamily")
        {
            MainInstruction = instruction,
            MainContent = content,
        }.Show();
    }
}
