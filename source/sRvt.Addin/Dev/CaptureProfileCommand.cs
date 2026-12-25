using System;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;
using sRvt.Capture.Project;

namespace sRvt.Addin.Dev;

/// <summary>
/// Where the time of a capture of every element goes, measured on a sample of the active project in a few
/// minutes: see <see cref="CaptureProfile"/>. Writes only a report, <c>%LOCALAPPDATA%\sRvt\wide\capture-profile.txt</c>,
/// and no capture. Development-only. It overwrites its report.
/// </summary>
/// <remarks>
/// For the dev harness with its gate closed, as <see cref="WideCaptureCommand"/>: see
/// <see cref="RvtDevHarness.HarnessQueryAttribute"/>. Without an open transaction the command refuses to run.
/// </remarks>
[RvtDevHarness.HarnessQuery]
[Transaction(TransactionMode.ReadOnly)]
public class CaptureProfileCommand : ExternalCommand
{
    private static string OutputDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sRvt", "wide");

    public static string ReportPath => Path.Combine(OutputDirectory, "capture-profile.txt");

    /// <summary>Whether to add the pass that checks <c>GeometryReadOptions.RecogniseRepeats</c> against reading every part.</summary>
    protected virtual bool CheckRepeats => false;

    public override void Execute()
    {
        Document? doc = Application.ActiveUIDocument?.Document;
        if (doc is null || doc.IsFamilyDocument)
        {
            Result = Autodesk.Revit.UI.Result.Failed;
            ErrorMessage = doc is null ? "No active document." : "The active document is a family; this command profiles projects.";
            return;
        }

        string report;
        DateTime started = DateTime.UtcNow;
        try
        {
            ProjectCaptureRun.RequireUnmodified(doc);
            if (!doc.IsModifiable && !doc.IsReadOnly)
                throw new InvalidOperationException("No transaction is open that would be rolled back. Run this with the harness's gate closed.");

            CaptureProfileReport profile = CaptureProfile.Run(doc, ScopeManifest.LoadWide(), ProfileSample.Target, CaptureProfile.Limit, CheckRepeats);
            report = profile.ToText();
            ErrorMessage = (profile.TimedOut is { } stopped ? $"timed out in {stopped}; " : "") +
                           $"{profile.Sampled} of {profile.Elements} elements, N = {profile.Step}; " +
                           $"document {(profile.ModifiedDocument ? "MODIFIED" : "not modified")}; {profile.TotalMs} ms" +
                           (profile.RepeatCheck.Ran
                               ? $"; repeats: {profile.RepeatCheck.NodesDiffer} nodes and {profile.RepeatCheck.BytesDiffer} shapes differ" +
                                 (profile.RepeatCheck.TimedOut ? " (timed out)" : "")
                               : "");
            if (!profile.Passed)
                Result = Autodesk.Revit.UI.Result.Failed;
        }
        catch (Exception ex)
        {
            report = CaptureProfileReport.Aborted(ex, started);
            ErrorMessage = report.Length > 1000 ? report.Substring(0, 1000) : report;
            Result = Autodesk.Revit.UI.Result.Failed;
        }

        Directory.CreateDirectory(OutputDirectory);
        File.WriteAllText(ReportPath, report);
    }
}

/// <summary>
/// <see cref="CaptureProfileCommand"/> with a fourth pass: every element's geometry read with and without
/// <c>GeometryReadOptions.RecogniseRepeats</c>, compared as a capture would write it. Fails when any element differs.
/// Writes the same report. Development-only.
/// </summary>
[RvtDevHarness.HarnessQuery]
[Transaction(TransactionMode.ReadOnly)]
public class CaptureProfileCheckRepeatsCommand : CaptureProfileCommand
{
    protected override bool CheckRepeats => true;
}
