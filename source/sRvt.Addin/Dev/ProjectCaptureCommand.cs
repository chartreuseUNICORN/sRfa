using System;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;
using sRvt.Capture.Project;

namespace sRvt.Addin.Dev;

/// <summary>
/// Step 3 of docs\PROJECT-CAPTURE-PLAN.md: captures the active project document twice in one run
/// (project settings, object styles, line styles, text styles, materials, filters, levels), writes
/// <c>%LOCALAPPDATA%\sRvt\project-capture.json</c> and <c>project-capture-2.json</c> canonically,
/// compares their bytes, validates the first, and writes the report to
/// <c>%LOCALAPPDATA%\sRvt\project-capture.txt</c>. Development-only; no transaction and no model
/// change. It overwrites its output.
/// </summary>
[Transaction(TransactionMode.Manual)]
public class ProjectCaptureCommand : ExternalCommand
{
    private static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sRvt");

    public static string ReportPath => Path.Combine(DefaultDirectory, "project-capture.txt");

    public override void Execute()
    {
        Document? doc = Application.ActiveUIDocument?.Document;
        if (doc is null || doc.IsFamilyDocument)
        {
            Result = Autodesk.Revit.UI.Result.Failed;
            ErrorMessage = doc is null ? "No active document." : "The active document is a family; this command captures projects.";
            return;
        }

        string report;
        try
        {
            ProjectCaptureRun run = ProjectCaptureRun.Execute(doc, DefaultDirectory, ScopeManifest.LoadDefault());
            report = run.ToReport();
            ErrorMessage = $"nodes {run.NodeCount}; byte-identical {(run.Identical ? "yes" : "no")}; " +
                           $"validator problems {run.Problems.Count}; root failures {run.RootFailures.Count}; " +
                           $"warnings {run.WarningCount}; {run.TotalMs} ms";
            if (!run.Passed)
                Result = Autodesk.Revit.UI.Result.Failed;
        }
        catch (Exception ex)
        {
            report = "PROJECT CAPTURE ABORTED: " + ex.GetType().FullName + ": " + ex.Message + Environment.NewLine + ex.StackTrace;
            ErrorMessage = report.Length > 1000 ? report.Substring(0, 1000) : report;
            Result = Autodesk.Revit.UI.Result.Failed;
        }

        Directory.CreateDirectory(DefaultDirectory);
        File.WriteAllText(ReportPath, report);
    }
}
