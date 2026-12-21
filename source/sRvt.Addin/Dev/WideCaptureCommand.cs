using System;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;
using sRvt.Capture.Project;

namespace sRvt.Addin.Dev;

/// <summary>
/// As <see cref="ProjectCaptureCommand"/>, with <see cref="ScopeManifest.LoadWide"/>: every element in full.
/// Also captures some elements alone and compares them with the whole. Writes to
/// <c>%LOCALAPPDATA%\sRvt\wide</c>; the report there names the slowest classes and members.
/// Development-only. It overwrites its output.
/// </summary>
/// <remarks>
/// For the dev harness with its gate closed: see <see cref="RvtDevHarness.HarnessQueryAttribute"/>. The harness
/// calls <see cref="Execute"/> itself, so the transaction attribute does not apply there. Without an open
/// transaction the command refuses to run, because nothing would undo what a member changes.
/// </remarks>
[RvtDevHarness.HarnessQuery]
[Transaction(TransactionMode.ReadOnly)]
public class WideCaptureCommand : ExternalCommand
{
    private const int PartSize = 200;

    private static string OutputDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sRvt", "wide");

    public static string ReportPath => Path.Combine(OutputDirectory, "project-capture.txt");

    /// <summary>Whether to test that each shape can be rebuilt: see <see cref="ScopeManifest.TestRebuild"/>. Off, as in a capture by the button.</summary>
    protected virtual bool TestRebuild => false;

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
        DateTime started = DateTime.UtcNow;
        try
        {
            ProjectCaptureRun.RequireUnmodified(doc);
            if (!doc.IsModifiable && !doc.IsReadOnly)
                throw new InvalidOperationException("No transaction is open that would be rolled back. Run this with the harness's gate closed.");

            ScopeManifest manifest = ScopeManifest.LoadWide();
            manifest.TestRebuild = TestRebuild;
            ProjectCaptureRun run = ProjectCaptureRun.Execute(doc, OutputDirectory, manifest, PartSize,
                CaptureLimit.ForElements(ProjectCapture.CountElements(doc)));
            report = run.ToReport();
            ErrorMessage = (run.TimedOut is { } stopped ? $"timed out: {stopped}; " : "") + $"nodes {run.NodeCount}; {run.FirstBytes} bytes; byte-identical {(run.Identical ? "yes" : "no")}; " +
                           $"validator problems {run.Problems.Count}; failed checks {run.FailedChecks.Count}; root failures {run.RootFailures.Count}; " +
                           $"part differences {run.PartProblems.Count}; warnings {run.WarningCount}; {run.TotalMs} ms";
            if (!run.Passed)
                Result = Autodesk.Revit.UI.Result.Failed;
        }
        catch (Exception ex)
        {
            report = ProjectCaptureRun.AbortedReport("WIDE CAPTURE", ex, OutputDirectory, started);
            ErrorMessage = report.Length > 1000 ? report.Substring(0, 1000) : report;
            Result = Autodesk.Revit.UI.Result.Failed;
        }

        Directory.CreateDirectory(OutputDirectory);
        File.WriteAllText(ReportPath, report);
    }
}

/// <summary>
/// <see cref="WideCaptureCommand"/> with <see cref="ScopeManifest.TestRebuild"/> on: each shape is rebuilt from its
/// record and compared with Revit's. Writes to the same place. Development-only.
/// </summary>
[RvtDevHarness.HarnessQuery]
[Transaction(TransactionMode.ReadOnly)]
public class WideCaptureTestedCommand : WideCaptureCommand
{
    protected override bool TestRebuild => true;
}
