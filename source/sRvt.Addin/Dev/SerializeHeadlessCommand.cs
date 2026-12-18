using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;

namespace sRvt.Addin.Dev;

/// <summary>
/// The family half of Capture Document with no user interface, for the RvtDevHarness hot-reload loop.
/// </summary>
/// <remarks>
/// <para>
/// Identical work to the family path of <see cref="Commands.CaptureDocumentCommand"/> — both call
/// <see cref="SerializeRunner"/> — minus every dialog. That is the entire reason it exists: a modal
/// save dialog inside a hot-loaded command blocks Revit's UI thread until a human answers it, which
/// defeats unattended iteration and can trip the harness's ExternalEvent timeout.
/// </para>
/// <para>
/// The report is written to a <b>file</b> rather than returned through the command message, because
/// <c>ExternalCommand.ErrorMessage</c> is capped at 1023 characters and is documented as displayed
/// only when the result is <c>Failed</c>. The report is routinely longer than that, and truncating
/// the assembly-provenance section would defeat the point of running this at all.
/// </para>
/// <para>
/// Development-only. It is deliberately not on the ribbon: it overwrites files without asking, which
/// is correct for an agent loop and wrong for a person.
/// </para>
/// </remarks>
[Transaction(TransactionMode.Manual)]
public class SerializeHeadlessCommand : ExternalCommand
{
    /// <summary>Overrides the output path. Otherwise <see cref="DefaultDirectory"/> is used.</summary>
    public const string OutputPathVariable = "REVITFAMILY_OUTPUT";

    /// <summary>
    /// Where the report always lands, whatever the JSON path. Fixed so the harness (and whoever is
    /// driving it) can read the result without having to parse it out of the command's output.
    /// </summary>
    public static string LastRunReportPath =>
        Path.Combine(DefaultDirectory, "last-run.report.txt");

    /// <summary>
    /// <c>%LOCALAPPDATA%\sRvt\</c>.
    /// </summary>
    /// <remarks>
    /// Deliberately NOT <see cref="Path.GetTempPath"/>: Revit redirects its process TEMP to a
    /// per-session GUID folder (measured — <c>%LOCALAPPDATA%\Temp\7a0b8d38-…\</c>), so a temp-based
    /// path is unpredictable from outside the process and changes every session. That defeats the
    /// entire purpose of a fixed report location. LocalApplicationData is stable across sessions and
    /// resolvable by the agent driving the loop.
    /// </remarks>
    private static string DefaultDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "sRvt");

    public override void Execute()
    {
        Document? doc = Application.ActiveUIDocument?.Document;

        if (doc is null)
        {
            Fail("No active document. Open a family (.rfa) before running this command.");
            return;
        }

        if (!doc.IsFamilyDocument)
        {
            Fail("The active document is a project, not a family (.rfa).");
            return;
        }

        FamilyReference? captured = SerializeRunner.TryCapture(doc, out string? error);
        if (captured is null)
        {
            Fail(error ?? "The family document could not be read.");
            return;
        }

        string outputPath = ResolveOutputPath(captured.FamilyName);
        RunOutcome outcome = SerializeRunner.WriteAndReport(captured, outputPath);

        WriteReport(outcome.Report, outputPath);

        if (!outcome.Ok)
        {
            Result = Autodesk.Revit.UI.Result.Failed;
            ErrorMessage = Shorten(outcome.Instruction + " — see " + LastRunReportPath);
        }
    }

    /// <summary>
    /// <see cref="OutputPathVariable"/> if set, else
    /// <c>%TEMP%\sRvt\&lt;familyName&gt;.family.json</c>.
    /// </summary>
    private static string ResolveOutputPath(string? familyName)
    {
        string? configured = null;
        try
        {
            configured = Environment.GetEnvironmentVariable(OutputPathVariable);
        }
        catch (Exception)
        {
            // A process denied environment access still gets the default; no reason to fail the run.
        }

        if (!string.IsNullOrEmpty(configured))
            return configured!;

        string name = SanitizeFileName(familyName);
        return Path.Combine(DefaultDirectory, name + ".family.json");
    }

    /// <summary>
    /// Writes the report beside the JSON and to <see cref="LastRunReportPath"/>. Both are best
    /// effort: the capture already succeeded by this point, and losing the transcript is not a
    /// reason to report the run as failed.
    /// </summary>
    private static void WriteReport(string report, string outputPath)
    {
        string beside = Path.Combine(
            Path.GetDirectoryName(outputPath) ?? DefaultDirectory,
            StripKnownExtensions(Path.GetFileName(outputPath)) + ".report.txt");

        foreach (string target in new[] { beside, LastRunReportPath })
        {
            try
            {
                string? directory = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                    Directory.CreateDirectory(directory);

                File.WriteAllText(target, report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch (Exception)
            {
                // Ignored deliberately — see the summary above.
            }
        }
    }

    /// <summary>Turns <c>Foo.family.json</c> into <c>Foo</c>, and <c>Foo.json</c> into <c>Foo</c>.</summary>
    private static string StripKnownExtensions(string fileName)
    {
        string stripped = Path.GetFileNameWithoutExtension(fileName);
        if (stripped.EndsWith(".family", StringComparison.OrdinalIgnoreCase))
            stripped = stripped.Substring(0, stripped.Length - ".family".Length);
        return stripped.Length == 0 ? "capture" : stripped;
    }

    private static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "family";

        var builder = new StringBuilder(name!.Length);
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char c in name!)
            builder.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);

        string result = builder.ToString().Trim();
        return result.Length == 0 ? "family" : result;
    }

    private void Fail(string message)
    {
        WriteReport(message, Path.Combine(DefaultDirectory, "capture.family.json"));
        Result = Autodesk.Revit.UI.Result.Failed;
        ErrorMessage = Shorten(message);
    }

    /// <summary>Revit truncates command messages past 1023 characters; do it deliberately instead.</summary>
    private static string Shorten(string message) =>
        message.Length <= 1000 ? message : message.Substring(0, 1000) + "…";
}
