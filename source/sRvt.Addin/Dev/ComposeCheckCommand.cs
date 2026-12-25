using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;
using Nice3point.Revit.Toolkit.Helpers;
using sRvt.Capture.Project;
using sRvt.Compose.Revit;

namespace sRvt.Addin.Dev;

/// <summary>
/// Composes the levels, level types, text note types, line styles and line patterns of a capture into
/// new documents that are closed without saving, with and without planted failures, and writes what
/// happened (see <see cref="ComposeCheck"/>). The user's document is only read, and only when no capture is given. Development-only; no dialogs. How to run
/// it is in docs\DEVLOOP.md.
/// </summary>
[Transaction(TransactionMode.Manual)]
public class ComposeCheckCommand : ExternalCommand
{
    /// <summary>The path of a project capture. Without it, the active project is captured.</summary>
    public const string SourceVariable = "SRVT_COMPOSE_SOURCE";

    /// <summary>The path of the report. Otherwise <c>%LOCALAPPDATA%\sRvt\compose-check.txt</c>.</summary>
    public const string ReportVariable = "SRVT_COMPOSE_REPORT";

    private static string DefaultReportPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sRvt", "compose-check.txt");

    public override void Execute()
    {
        string path = Environment.GetEnvironmentVariable(ReportVariable) is { Length: > 0 } given ? given : DefaultReportPath;
        string started = "started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        // Replaces an older report first, so that its PASS cannot stand for a run that never finished.
        if (!TryWrite(path, "FAIL: the check has not finished, " + started)) return;

        string report;
        try
        {
            // ExternalCommand does this as well when Revit or the ribbon runs the command. Done here too
            // so that it also holds for a caller that invokes Execute itself.
            using (ResolveHelper.BeginAssemblyResolveScope<ComposeCheckCommand>())
                report = Check();
        }
        catch (Exception ex)
        {
            report = "FAIL: the check was aborted" + Environment.NewLine + ex;
        }

        int end = report.IndexOfAny(['\r', '\n']);
        report = report.Insert(end < 0 ? report.Length : end, ", " + started);
        if (!TryWrite(path, report)) return;

        // The result stays Succeeded also for FAIL, unlike in the other dev commands: for a failed command
        // Revit shows the message in a dialog (IExternalCommand.Execute in RevitAPIUI.xml), and nobody may
        // be there to close it. Read the first line of the report.
        string message = path + Environment.NewLine + report;
        ErrorMessage = message.Length > 1000 ? message.Substring(0, 1000) : message;
    }

    /// <summary>On failure only the command's message says so, because an exception could open a dialog.</summary>
    private bool TryWrite(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"FAIL: the report could not be written to {path}: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// A method of its own that is never inlined: the runtime loads the sRvt libraries when it compiles
    /// the method that uses them, and that has to be after resolving is set up.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private string Check()
    {
        DocumentCapture source;
        if (Environment.GetEnvironmentVariable(SourceVariable) is { Length: > 0 } path)
        {
            source = DocumentCaptureFile.Read(path);
        }
        else
        {
            Document? doc = Application.ActiveUIDocument?.Document;
            if (doc is null || doc.IsFamilyDocument)
                return $"FAIL: open a project, or set {SourceVariable} to a project capture";

            // Nothing here is composed with its geometry, which is most of the time a capture takes.
            ScopeManifest manifest = ScopeManifest.LoadDefault();
            manifest.Geometry = GeometryLevel.None;
            source = ProjectCapture.Capture(doc, manifest, DateTime.UtcNow, out _, out _);
        }

        return ComposeCheck.Run(Application.Application, source).Report;
    }
}
