using System;
using System.Globalization;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.UI;
using Nice3point.Revit.Toolkit.External;
using sRvt.Legacy;
using sRvt.Serialization;
using WinForms = System.Windows.Forms;
// System.Windows.Forms.TaskDialog exists on net8.0-windows (R25/R26) but not on net48
// (R22-R24), so the bare name is ambiguous on the newer runtime only. Alias it explicitly
// rather than rely on which usings happen to be in scope.
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace sRvt.Addin.Commands;

/// <summary>
/// The inverse of <see cref="CaptureDocumentCommand"/>. In a project, it creates chosen elements of a
/// project capture (<see cref="ComposeRunner"/>). In a family, it only reads a canonical family JSON file
/// and says what it would have to build: that half is <b>deliberately a stub</b>, and the remarks are about it.
/// </summary>
/// <remarks>
/// <para>
/// It exists to close the loop in the design — the canonical format is only genuinely a contract if
/// it can be written <i>and</i> read back into a document, and naming the command makes the missing
/// half visible instead of leaving it as an unstated assumption.
/// </para>
/// <para>
/// The read half is real: it loads the file, reports exactly what it would have to build, and then
/// says plainly that it does not build it. A stub that did nothing at all would be dead weight;
/// this one at least proves the file parses in a Revit session and states the size of the job.
/// </para>
/// <para>
/// <b>Why the rest is not written.</b> Authoring a family document is not the mirror image of
/// reading one. Parameters have creation order and formula dependencies; types must exist before
/// their values can be set; connectors need host geometry that the canonical model does not
/// describe; and none of the captured UniqueIds can be reproduced, so a rebuilt family is a new
/// family that merely resembles the original. Every one of those is a design decision, not a
/// coding task, and guessing at them inside a stub would be worse than leaving it honest.
/// </para>
/// </remarks>
[Transaction(TransactionMode.Manual)]
public class CreateFromSerializedCommand : ExternalCommand
{
    public override void Execute()
    {
        if (Application.ActiveUIDocument?.Document is not { } document)
        {
            Show("No active document", "Open a project or a family before running Create From Serialized.");
            return;
        }

        try
        {
            if (document.IsFamilyDocument)
                DescribeFamily();
            else
                ComposeRunner.Run(document);
        }
        catch (Exception ex)
        {
            // Both paths catch what they expect; this keeps the rest out of Revit's "command failed" dialog.
            Show("Create From Serialized failed", ExceptionText.For(ex));
        }
    }

    private static void DescribeFamily()
    {
        string? path = AskWhichFile();
        if (path is null) return; // cancelled

        FamilyReference family;
        try
        {
            string json = CanonicalJson.ReadText(path);

            // A project capture carries a top-level kind; a family file has none. Without this
            // check the family reader would accept a project capture as an empty family.
            string? kind = DocumentCaptureFile.DetectKind(json);
            if (kind is not null)
            {
                Show("Not a family file",
                    "The file is a \"" + kind + "\" capture, not canonical family JSON. "
                    + "In a family, Create From Serialized reads family files (.family.json) only. "
                    + "To create elements of a project capture, open a project first.");
                return;
            }

            family = FamRefReader.Read(json);
        }
        catch (Exception ex)
        {
            Show("Could not read the file",
                "The file was selected but could not be read as canonical family JSON.\n\n" + ExceptionText.For(ex));
            return;
        }

        var report = new StringBuilder();
        report.Append("Read ").AppendLine(path);
        report.AppendLine();
        report.AppendLine("Creating a family is not implemented. It would have to construct:");
        report.AppendLine();
        report.Append("  family      ").AppendLine(family.FamilyName ?? "<unnamed>");
        report.Append("  category    ").AppendLine(family.Category ?? "<not recorded>");
        report.Append("  parameters  ").AppendLine(Count(family.Parameters.Count));
        report.Append("  types       ").AppendLine(Count(family.Types.Count));
        report.Append("  elements    ").AppendLine(Count(family.Elements.Count));
        report.Append("  dimensions  ").AppendLine(Count(family.Dimensions.Count));
        report.AppendLine();
        report.AppendLine(
            "What stands between this and a working implementation is design, not typing: "
            + "parameters have creation order and formula dependencies, types must exist before "
            + "their values can be set, connectors need host geometry the canonical model does not "
            + "describe, and no captured UniqueId can be reproduced — so a rebuilt family would be "
            + "a new family that resembles the original rather than the same one.");

        if (family.Warnings.Count > 0)
        {
            report.AppendLine();
            report.Append("The file also carries ").Append(Count(family.Warnings.Count))
                  .AppendLine(" capture warning(s), so it may not describe the family completely:");
            foreach (string warning in family.Warnings)
                report.Append("  - ").AppendLine(warning);
        }

        Show("Create From Serialized — not implemented", report.ToString());
    }

    private static string? AskWhichFile()
    {
        using var dialog = new WinForms.OpenFileDialog
        {
            Title = "Select canonical family JSON",
            Filter = "Canonical family JSON (*.family.json)|*.family.json|JSON (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
        };

        return dialog.ShowDialog() == WinForms.DialogResult.OK ? dialog.FileName : null;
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
