using System;
using System.Globalization;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.UI;
using Nice3point.Revit.Toolkit.External;
using sRfa.Legacy;
using WinForms = System.Windows.Forms;
// System.Windows.Forms.TaskDialog exists on net8.0-windows (R25/R26) but not on net48
// (R22-R24), so the bare name is ambiguous on the newer runtime only. Alias it explicitly
// rather than rely on which usings happen to be in scope.
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace sRfa.Addin.Commands;

/// <summary>
/// Ribbon command: reads a canonical family JSON file and reports what it would have to build.
/// Not implemented — does not construct the family document.
/// </summary>
[Transaction(TransactionMode.Manual)]
public class CreateSerializedFamilyCommand : ExternalCommand
{
    public override void Execute()
    {
        string? path = AskWhichFile();
        if (path is null) return; // cancelled

        FamilyReference family;
        try
        {
            family = FamRefReader.ReadFile(path);
        }
        catch (Exception ex)
        {
            Show("Could not read the file",
                "The file was selected but could not be read as canonical family JSON.\n\n" + ex);
            return;
        }

        var report = new StringBuilder();
        report.Append("Read ").AppendLine(path);
        report.AppendLine();
        report.AppendLine("This command is not implemented. It would have to construct:");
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
            Filter = "Family JSON (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
        };

        return dialog.ShowDialog() == WinForms.DialogResult.OK ? dialog.FileName : null;
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static void Show(string instruction, string content)
    {
        new TaskDialog("sRfa")
        {
            MainInstruction = instruction,
            MainContent = content,
        }.Show();
    }
}
