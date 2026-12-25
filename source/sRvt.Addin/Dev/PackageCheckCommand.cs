using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;
using sRvt.Capture.Project;
using sRvt.Serialization;

namespace sRvt.Addin.Dev;

/// <summary>
/// Times a capture of every element saved as a package (docs/FORMAT.md, "Packages"), by the steps of the button with
/// its dialogs answered, and checks the file. Writes to <c>%LOCALAPPDATA%\sRvt\package</c>; the report is
/// <c>package-check.txt</c> there. Development-only. It overwrites its output.
/// </summary>
/// <remarks>As for <see cref="WideCaptureCommand"/>, run it with the harness's gate closed.</remarks>
[RvtDevHarness.HarnessQuery]
[Transaction(TransactionMode.ReadOnly)]
public class PackageCheckCommand : ExternalCommand
{
    protected static string LocalFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sRvt");

    protected static string OutputDirectory => Path.Combine(LocalFolder, "package");

    public override void Execute()
    {
        var report = new StringBuilder();
        report.AppendLine($"PACKAGE CHECK {DateTime.UtcNow:u}, {RuntimeInformation.FrameworkDescription}, {Environment.ProcessorCount} processors");
        Directory.CreateDirectory(OutputDirectory);
        try
        {
            Run(report);
        }
        catch (Exception ex)
        {
            report.AppendLine("FAILED").AppendLine(ExceptionText.For(ex));
            Result = Autodesk.Revit.UI.Result.Failed;
        }

        File.WriteAllText(Path.Combine(OutputDirectory, "package-check.txt"), report.ToString());
        ErrorMessage = report.Length > 3000 ? report.ToString(0, 3000) : report.ToString();
    }

    protected virtual void Run(StringBuilder report)
    {
        Document doc = Application.ActiveUIDocument?.Document ?? throw new InvalidOperationException("No active document.");
        if (doc.IsFamilyDocument) throw new InvalidOperationException("The active document is a family; this command captures projects.");
        ProjectCaptureRun.RequireUnmodified(doc);
        if (!doc.IsModifiable && !doc.IsReadOnly)
            throw new InvalidOperationException("No transaction is open that would be rolled back. Run this with the harness's gate closed.");

        string package = Path.Combine(OutputDirectory, "capture" + ProjectFileName.Extension);
        string shown = "";
        var clock = Stopwatch.StartNew();
        long read = 0, ready = 0, saved = 0;
        new ProjectCaptureFlow(
            () => new CaptureChoices { Elements = ProjectCapture.CountElements(doc) },
            (ScopeManifest manifest, NodeSpool nodes, CancellationToken cancellation, out System.Collections.Generic.List<string> rootFailures) =>
            {
                SpooledCapture capture = ProjectCapture.Capture(doc, manifest, DateTime.UtcNow, nodes, null, out _, out rootFailures, cancellation);
                read = clock.ElapsedMilliseconds;
                return capture;
            },
            _ =>
            {
                ready = clock.ElapsedMilliseconds;
                return package;
            },
            (instruction, text) =>
            {
                saved = clock.ElapsedMilliseconds;
                shown = instruction + "\n" + text;
            }).Run();

        report.AppendLine($"reading Revit                 {Seconds(read)}");
        report.AppendLine($"writing the text, checking it {Seconds(ready - read)}");
        report.AppendLine($"saving the package            {Seconds(saved - ready)}");
        report.AppendLine(shown);
        if (ready == 0) throw new InvalidOperationException("The capture was not saved.");
        Check(report, package);
    }

    /// <summary>Validates a package and times what a reader of one object does.</summary>
    protected static void Check(StringBuilder report, string package)
    {
        report.AppendLine($"package                       {new FileInfo(package).Length:N0} bytes");
        Time(report, "validate, index included", () =>
        {
            int problems = DocumentCaptureValidator.ValidateFile(package).Count;
            if (problems > 0) throw new InvalidOperationException($"The package has {problems} problem(s).");
        });

        string key = "";
        Time(report, "open", () =>
        {
            using CaptureFileSource source = CaptureFileSource.Open(package);
            key = source.Keys().First();
        });
        Time(report, "open and read one object", () =>
        {
            using CaptureFileSource source = CaptureFileSource.Open(package);
            source.Node(key);
        });
    }

    protected static void Time(StringBuilder report, string what, Action action)
    {
        int collections = GC.CollectionCount(2);
        var clock = Stopwatch.StartNew();
        action();
        report.AppendLine($"{what,-30}{Seconds(clock.ElapsedMilliseconds)}, {GC.CollectionCount(2) - collections} full collections");
    }

    private static string Seconds(long milliseconds) => $"{milliseconds / 1000.0,8:F2} s";
}

/// <summary>
/// The saving alone, from the last capture that <see cref="WideCaptureCommand"/> wrote: a fraction of a minute, where
/// <see cref="PackageCheckCommand"/> reads the whole model first. Needs no document. Development-only.
/// </summary>
[RvtDevHarness.HarnessQuery]
[Transaction(TransactionMode.ReadOnly)]
public class PackageFileCheckCommand : PackageCheckCommand
{
    protected override void Run(StringBuilder report)
    {
        string source = Path.Combine(LocalFolder, "wide", ProjectCaptureRun.FirstFileName);
        string zipped = Path.Combine(OutputDirectory, "file.json.gz");
        string package = Path.Combine(OutputDirectory, "file.project.zip");
        string back = Path.Combine(OutputDirectory, "file.json");
        report.AppendLine($"source                        {new FileInfo(source).Length:N0} bytes, {File.GetLastWriteTimeUtc(source):u}");
        Time(report, "save as .gz, encoded again", () => DocumentCaptureFile.SaveFile(source, zipped));
        report.AppendLine($"gzip                          {new FileInfo(zipped).Length:N0} bytes");
        Time(report, "save as .gz, copied", () => DocumentCaptureFile.CopyFile(source, zipped));
        Time(report, "save as a package, copied", () => DocumentCaptureFile.CopyFile(source, package));
        Check(report, package);
        DocumentCaptureFile.CopyFile(package, back);
        report.AppendLine($"text of the package           {(Hash(source) == Hash(back) ? "the same bytes as the source" : "NOT the bytes of the source")}");
        File.Delete(back);
    }

    private static string Hash(string path)
    {
        using FileStream file = File.OpenRead(path);
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(file));
    }
}
