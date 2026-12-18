using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;
using sRvt.Geometry;

namespace sRvt.Addin.Dev;

/// <summary>
/// Step G2 of docs\GEOMETRY-PLAN.md: the geometry of every element in the active document to JSON
/// text and back to solids. Writes the report to <c>%LOCALAPPDATA%\sRvt\geometry-roundtrip.txt</c>.
/// Development-only; no transaction and no model change. It overwrites its output.
/// </summary>
[Transaction(TransactionMode.Manual)]
public class GeometryRoundTripCommand : ExternalCommand
{
    public static string ReportPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sRvt", "geometry-roundtrip.txt");

    public override void Execute()
    {
        Document? doc = Application.ActiveUIDocument?.Document;
        if (doc is null)
        {
            Result = Autodesk.Revit.UI.Result.Failed;
            ErrorMessage = "No active document.";
            return;
        }

        string summary;
        try
        {
            string report = GeometryRoundTrip.Run(doc, ReportPath);
            summary = report.Split('\n').Skip(1).First().TrimEnd('\r');
        }
        catch (Exception ex)
        {
            summary = "FAIL: GEOMETRY ROUND TRIP ABORTED: " + ex.GetType().FullName + ": " + ex.Message;
            Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);
            File.WriteAllText(ReportPath, summary + Environment.NewLine + ex.StackTrace);
        }

        ErrorMessage = summary.Length > 1000 ? summary.Substring(0, 1000) : summary;
        if (!summary.StartsWith("PASS", StringComparison.Ordinal))
            Result = Autodesk.Revit.UI.Result.Failed;
    }
}
