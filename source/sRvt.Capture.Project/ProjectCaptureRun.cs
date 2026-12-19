using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using Autodesk.Revit.DB;

namespace sRvt.Capture.Project;

/// <summary>
/// The step-3 double capture: capture the document twice in one run, write both canonically,
/// compare bytes, validate the first, and report. Pure read; no transaction.
/// </summary>
/// <remarks>
/// Both captures carry the same <see cref="DocumentCapture.CapturedUtc"/> (taken once, at
/// second precision) so that the comparison measures content, not the clock.
/// </remarks>
public sealed class ProjectCaptureRun
{
    public const string FirstFileName = "project-capture.json";
    public const string SecondFileName = "project-capture-2.json";

    public string FirstPath { get; private set; } = "";
    public string SecondPath { get; private set; } = "";
    public long FirstBytes { get; private set; }
    public bool Identical { get; private set; }
    public string? FirstDifference { get; private set; }

    /// <summary>Every member and parameter that differs, by class (<see cref="CaptureDifference.Places"/>).</summary>
    public List<string> Differences { get; private set; } = new();

    public List<string> Problems { get; private set; } = new();

    /// <summary>Roots that threw, or yielded no nodes without being optional. Non-empty fails the run.</summary>
    public List<string> RootFailures { get; private set; } = new();

    /// <summary>Whether <see cref="Document.IsModified"/> is another after the run. A capture changes nothing, so this fails the run.</summary>
    public bool ModifiedDocument { get; private set; }

    /// <summary>How many elements were captured again by a selection. Zero when that was not asked for.</summary>
    public int PartSize { get; private set; }

    /// <summary>Where the capture of a selection was not the same as that part of the whole.</summary>
    public List<string> PartProblems { get; private set; } = new();

    /// <summary>Which capture reached the time limit, and the limit. Null when none did. What would follow was not done.</summary>
    public string? TimedOut { get; private set; }

    /// <summary>The run's verdict: in time, byte-identical, valid, every root captured, the document as it was, and a part equal to the whole.</summary>
    public bool Passed => TimedOut is null && Identical && Problems.Count == 0 && RootFailures.Count == 0 && !ModifiedDocument && PartProblems.Count == 0;
    public int WarningCount { get; private set; }
    public int NodeCount { get; private set; }
    public int ShapeCount { get; private set; }
    public SortedDictionary<string, int> NodesByClass { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, int> NodesByArea { get; } = new(StringComparer.Ordinal);
    public long FirstCaptureMs { get; private set; }
    public long SecondCaptureMs { get; private set; }
    public long WriteMs { get; private set; }

    /// <summary>Managed memory in use right after the first capture, garbage included.</summary>
    public long ManagedBytes { get; private set; }

    public long TotalMs { get; private set; }

    private const int Slowest = 25;
    private readonly CaptureTimings _timings = new();
    private CaptureTimings? _unfinished;
    private TimeSpan? _limit;
    private bool _compared;
    private string _earlierFiles = "";
    private readonly List<string> _elements = new();

    /// <summary>Run with the checked-in manifest and return the report text (the reflection-friendly entry point).</summary>
    public static string Run(Document document, string outputDirectory) =>
        Execute(document, outputDirectory, ScopeManifest.LoadDefault()).ToReport();

    /// <param name="document">The document to capture.</param>
    /// <param name="outputDirectory">Where both files go. Files of an earlier run are replaced.</param>
    /// <param name="manifest">What to read.</param>
    /// <param name="partSize">
    /// How many elements to capture once more by a selection, to compare with the capture of everything.
    /// Zero skips this. The manifest must have no selection of its own.
    /// </param>
    /// <param name="limit">How long each capture may take. When one takes longer it is dropped, and no other is started.</param>
    public static ProjectCaptureRun Execute(Document document, string outputDirectory, ScopeManifest manifest, int partSize = 0, TimeSpan? limit = null)
    {
        if (partSize > 0 && manifest.Selection is not null)
            throw new ArgumentException("The manifest has a selection of its own.", nameof(partSize));

        var run = new ProjectCaptureRun { _limit = limit };
        var total = Stopwatch.StartNew();
        var now = DateTime.UtcNow;
        var capturedUtc = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, DateTimeKind.Utc);
        var modified = document.IsModified;

        Directory.CreateDirectory(outputDirectory);
        run.FirstPath = Path.Combine(outputDirectory, FirstFileName);
        run.SecondPath = Path.Combine(outputDirectory, SecondFileName);

        // Each step is a method of its own, so that one capture is not held while the next is made.
        if (run.CaptureFirst(document, manifest, capturedUtc))
        {
            run.FirstBytes = new FileInfo(run.FirstPath).Length;
            if (run.CaptureSecond(document, manifest, capturedUtc))
            {
                run.Identical = SameBytes(run.FirstPath, run.SecondPath);
                run._compared = true;
                if (!run.Identical)
                    run.FindDifferences();
            }

            run.CheckFirst(document, manifest, capturedUtc, run.TimedOut is null ? partSize : 0);
        }

        run._earlierFiles = CaptureReport.EarlierFiles(now, run.FirstPath, run.SecondPath);
        run.ModifiedDocument = document.IsModified != modified;
        run.TotalMs = total.ElapsedMilliseconds;
        return run;
    }

    /// <summary>
    /// Fails for a document with unsaved changes: after a capture of one, <see cref="ModifiedDocument"/>
    /// could not say whether the capture changed it.
    /// </summary>
    public static void RequireUnmodified(Document document)
    {
        if (document.IsModified)
            throw new InvalidOperationException("The document has unsaved changes. Save it or open it again first, so that the run can tell whether the capture changes it.");
    }

    /// <summary>The report of a run that <paramref name="exception"/> ended.</summary>
    /// <param name="title">Which run.</param>
    /// <param name="exception">What ended it.</param>
    /// <param name="outputDirectory">As for <see cref="Execute"/>.</param>
    /// <param name="startedUtc">When the run started.</param>
    public static string AbortedReport(string title, Exception exception, string outputDirectory, DateTime startedUtc) =>
        CaptureReport.Aborted(title, exception, startedUtc, Path.Combine(outputDirectory, FirstFileName), Path.Combine(outputDirectory, SecondFileName));

    private DocumentCapture? WithinLimit(string which, CaptureTimings timings, Func<CancellationToken, DocumentCapture> capture)
    {
        var made = CaptureLimit.Run(_limit, capture);
        if (made is null)
        {
            TimedOut = string.Format(CultureInfo.InvariantCulture, "the {0} capture, after {1:0.##} minutes", which, _limit!.Value.TotalMinutes);
            _unfinished = timings;
        }

        return made;
    }

    /// <returns>Whether it was made within the limit.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool CaptureFirst(Document document, ScopeManifest manifest, DateTime capturedUtc)
    {
        var watch = Stopwatch.StartNew();
        var areas = new Dictionary<string, string>();
        var rootFailures = new List<string>();
        var capture = WithinLimit("first", _timings, stop =>
            ProjectCapture.Capture(document, manifest, capturedUtc, _timings, out areas, out rootFailures, stop));
        FirstCaptureMs = watch.ElapsedMilliseconds;
        if (capture is null)
            return false;

        ManagedBytes = GC.GetTotalMemory(forceFullCollection: false);
        RootFailures = rootFailures;
        watch.Restart();
        DocumentCaptureFile.Write(capture, FirstPath);
        WriteMs = watch.ElapsedMilliseconds;

        WarningCount = capture.Warnings.Count;
        NodeCount = capture.Nodes.Count;
        ShapeCount = capture.Geometry.Count;
        foreach (var node in capture.Nodes)
        {
            var className = node.Value.Class ?? "(none)";
            NodesByClass[className] = NodesByClass.TryGetValue(className, out var n) ? n + 1 : 1;
            var area = areas.TryGetValue(node.Key, out var a) ? a : "(none)";
            NodesByArea[area] = NodesByArea.TryGetValue(area, out var m) ? m + 1 : 1;
            if (area is not (ProjectCapture.GeometryArea or ProjectCapture.StubArea) && !CaptureDifference.NotElements.Contains(className))
                _elements.Add(node.Key);
        }

        return true;
    }

    /// <returns>Whether it was made within the limit.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool CaptureSecond(Document document, ScopeManifest manifest, DateTime capturedUtc)
    {
        var watch = Stopwatch.StartNew();
        var timings = new CaptureTimings();
        var capture = WithinLimit("second", timings, stop =>
            ProjectCapture.Capture(document, manifest, capturedUtc, timings, out _, out _, stop));
        SecondCaptureMs = watch.ElapsedMilliseconds;
        if (capture is null)
            return false;

        DocumentCaptureFile.Write(capture, SecondPath);
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void FindDifferences()
    {
        try
        {
            var first = File.ReadAllText(FirstPath);
            var second = File.ReadAllText(SecondPath);
            FirstDifference = FindFirstDifference(first, second);
            Differences = CaptureDifference.Places(DocumentCaptureFile.Parse(first), DocumentCaptureFile.Parse(second));
        }
        catch (Exception exception) when (IsTooLarge(exception))
        {
            FirstDifference ??= "(the files are too large to be compared in one piece)";
        }
    }

    /// <summary>A .NET string holds about a billion characters, and the JSON reader less.</summary>
    private static bool IsTooLarge(Exception exception) =>
        exception is OutOfMemoryException or OverflowException or ArgumentException;

    /// <summary>Validate the first file, and compare a part of it with a capture of that part alone.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CheckFirst(Document document, ScopeManifest manifest, DateTime capturedUtc, int partSize)
    {
        DocumentCapture whole;
        try
        {
            var text = File.ReadAllText(FirstPath);
            whole = DocumentCaptureFile.Parse(text);
            Problems = DocumentCaptureValidator.Validate(whole, text);
        }
        catch (Exception exception) when (IsTooLarge(exception))
        {
            Problems = new List<string> { "the file is too large to be read back and validated in one piece." };
            return;
        }

        if (partSize == 0)
            return;

        var selected = CaptureDifference.Spread(_elements, partSize);
        manifest.Selection = new ScopeSelection { UniqueIds = selected };
        try
        {
            var timings = new CaptureTimings();
            var failures = new List<string>();
            var part = WithinLimit("selection's", timings, stop =>
                ProjectCapture.Capture(document, manifest, capturedUtc, timings, out _, out failures, stop));
            if (part is null)
                return;

            PartProblems = failures.Concat(CaptureDifference.Part(whole, part, selected)).ToList();
            PartSize = selected.Count;
        }
        finally
        {
            manifest.Selection = null;
        }
    }

    private static bool SameBytes(string left, string right)
    {
        using var a = new BufferedStream(File.OpenRead(left), 1 << 16);
        using var b = new BufferedStream(File.OpenRead(right), 1 << 16);
        if (a.Length != b.Length)
            return false;

        int value;
        while ((value = a.ReadByte()) >= 0)
        {
            if (value != b.ReadByte())
                return false;
        }

        return true;
    }

    public string ToReport()
    {
        var report = new StringBuilder();
        report.AppendLine("=== PROJECT CAPTURE (double) ===");
        report.AppendLine("result        : " + (Passed ? "PASS" : "FAIL"));
        if (_unfinished is not null)
        {
            report.AppendLine("timed out     : " + TimedOut + "; what follows it was not done");
            report.AppendLine(_earlierFiles);
            foreach (var line in _unfinished.Progress())
                report.AppendLine(line);
            foreach (var line in _unfinished.Lines(Slowest))
                report.AppendLine(line);
            if (_unfinished == _timings)
            {
                report.AppendLine("document      : " + (ModifiedDocument ? "MODIFIED by the capture" : "not modified"));
                report.AppendLine("elapsed ms    : total " + TotalMs);
                return report.ToString();
            }

            report.AppendLine("--- the first capture ---");
        }

        report.AppendLine("file          : " + FirstPath + " (" + FirstBytes.ToString(CultureInfo.InvariantCulture) + " bytes)");
        report.AppendLine("second        : " + SecondPath);
        report.AppendLine("byte-identical: " + (Identical ? "yes" : _compared ? "no" : "not compared"));
        if (FirstDifference is not null)
            report.AppendLine("first diff    : " + FirstDifference);
        foreach (var difference in Differences)
            report.AppendLine("  " + difference);
        report.AppendLine("validator     : " + Problems.Count.ToString(CultureInfo.InvariantCulture) + " problems");
        foreach (var problem in Problems.Take(20))
            report.AppendLine("  " + problem);
        report.AppendLine("root failures : " + RootFailures.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var failure in RootFailures)
            report.AppendLine("  " + failure);
        report.AppendLine("document      : " + (ModifiedDocument ? "MODIFIED by the capture" : "not modified"));
        if (PartSize > 0)
        {
            report.AppendLine("selection     : " + PartSize.ToString(CultureInfo.InvariantCulture) + " elements captured alone, "
                              + PartProblems.Count.ToString(CultureInfo.InvariantCulture) + " differences from the whole");
            foreach (var problem in PartProblems.Take(20))
                report.AppendLine("  " + problem);
        }

        report.AppendLine("warnings      : " + WarningCount.ToString(CultureInfo.InvariantCulture));
        report.AppendLine("elapsed ms    : first " + FirstCaptureMs + ", second " + SecondCaptureMs + ", total " + TotalMs + ", writing " + WriteMs);
        report.AppendLine("memory        : " + (ManagedBytes / (1024 * 1024)).ToString(CultureInfo.InvariantCulture) + " MB managed after the first capture");
        report.AppendLine("nodes         : " + NodeCount.ToString(CultureInfo.InvariantCulture));
        report.AppendLine("shapes        : " + ShapeCount.ToString(CultureInfo.InvariantCulture));
        foreach (var line in _timings.Lines(Slowest))
            report.AppendLine(line);
        report.AppendLine("--- nodes by area ---");
        foreach (var pair in NodesByArea)
            report.AppendLine("  " + pair.Key + ": " + pair.Value.ToString(CultureInfo.InvariantCulture));
        report.AppendLine("--- nodes by class ---");
        foreach (var pair in NodesByClass)
            report.AppendLine("  " + pair.Key + ": " + pair.Value.ToString(CultureInfo.InvariantCulture));
        return report.ToString();
    }

    /// <summary>The JSON path of the first difference between two documents, in document order.</summary>
    public static string FindFirstDifference(string left, string right)
    {
        using var a = JsonDocument.Parse(left);
        using var b = JsonDocument.Parse(right);
        return Compare(a.RootElement, b.RootElement, "$") ?? "(no structural difference; bytes differ)";
    }

    private static string? Compare(JsonElement a, JsonElement b, string path)
    {
        if (a.ValueKind != b.ValueKind)
            return path + " (" + a.ValueKind + " vs " + b.ValueKind + ")";

        switch (a.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var left = a.EnumerateObject().ToList();
                var right = b.EnumerateObject().ToList();
                for (var i = 0; i < Math.Min(left.Count, right.Count); i++)
                {
                    if (left[i].Name != right[i].Name)
                        return path + " (key '" + left[i].Name + "' vs '" + right[i].Name + "')";

                    var found = Compare(left[i].Value, right[i].Value, path + "['" + left[i].Name + "']");
                    if (found is not null)
                        return found;
                }

                return left.Count == right.Count ? null : path + " (" + left.Count + " vs " + right.Count + " keys)";
            }

            case JsonValueKind.Array:
            {
                var left = a.EnumerateArray().ToList();
                var right = b.EnumerateArray().ToList();
                for (var i = 0; i < Math.Min(left.Count, right.Count); i++)
                {
                    var found = Compare(left[i], right[i], path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]");
                    if (found is not null)
                        return found;
                }

                return left.Count == right.Count ? null : path + " (" + left.Count + " vs " + right.Count + " items)";
            }

            default:
                var x = a.GetRawText();
                var y = b.GetRawText();
                return x == y ? null : path + " (" + Clip(x) + " vs " + Clip(y) + ")";
        }
    }

    private static string Clip(string text) => text.Length <= 120 ? text : text.Substring(0, 120) + "...";
}
