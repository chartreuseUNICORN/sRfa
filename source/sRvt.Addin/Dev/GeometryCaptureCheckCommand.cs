using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;
using sRvt.Capture.Project;

namespace sRvt.Addin.Dev;

/// <summary>
/// Step G3 of docs\GEOMETRY-PLAN.md: checks the geometry in a capture of the active project. Moves one
/// instance inside a transaction that is rolled back: the selected one if exactly one family instance
/// is selected, otherwise one that nothing depends on. Writes the report to
/// <c>%LOCALAPPDATA%\sRvt\geometry-capture.txt</c> and the two captures to the folder
/// <c>geometry-capture</c> beside it. Development-only. It overwrites its output.
/// </summary>
[Transaction(TransactionMode.Manual)]
public class GeometryCaptureCheckCommand : ExternalCommand
{
    private static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sRvt");

    public static string ReportPath => Path.Combine(DefaultDirectory, "geometry-capture.txt");

    public override void Execute()
    {
        var ui = Application.ActiveUIDocument;
        Document? doc = ui?.Document;
        if (ui is null || doc is null || doc.IsFamilyDocument)
        {
            Result = Autodesk.Revit.UI.Result.Failed;
            ErrorMessage = doc is null ? "No active document." : "The active document is a family; this command checks projects.";
            return;
        }

        string report;
        try
        {
            var selected = ui.Selection.GetElementIds().Select(id => doc.GetElement(id)).OfType<FamilyInstance>().ToList();
            report = GeometryCaptureCheck.Run(doc, Path.Combine(DefaultDirectory, "geometry-capture"),
                selected.Count == 1 ? selected[0].UniqueId : null);
        }
        catch (Exception ex)
        {
            report = "GEOMETRY IN THE PROJECT CAPTURE" + Environment.NewLine
                + "FAIL: ABORTED: " + ex.GetType().FullName + ": " + ex.Message + Environment.NewLine + ex.StackTrace;
        }

        Directory.CreateDirectory(DefaultDirectory);
        File.WriteAllText(ReportPath, report);

        string summary = report.Split('\n')[1].TrimEnd('\r');
        ErrorMessage = summary.Length > 1000 ? summary.Substring(0, 1000) : summary;
        if (!summary.StartsWith("PASS", StringComparison.Ordinal))
            Result = Autodesk.Revit.UI.Result.Failed;
    }
}
