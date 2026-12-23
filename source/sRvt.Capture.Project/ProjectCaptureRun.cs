using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using sRvt.Serialization;

namespace sRvt.Capture.Project;

/// <summary>
/// The step-3 double capture: capture the document twice in one run, write both canonically,
/// compare bytes, validate the first, and report. Pure read; no transaction.
/// </summary>
/// <remarks>
/// <para>
/// Both captures go through a <see cref="NodeSpool"/> on disk, as the add-in's Capture Document does without a removal,
/// so that the run shows the time and memory of that.
/// </para>
/// <para>
/// Both captures carry the same <see cref="DocumentCapture.CapturedUtc"/> (taken once, at
/// second precision) so that the comparison measures content, not the clock.
/// </para>
/// </remarks>
public sealed class ProjectCaptureRun
{
    public const string FirstFileName = "project-capture.json";
    public const string SecondFileName = "project-capture-2.json";

    public string FirstPath { get; private set; } = "";
    public string SecondPath { get; private set; } = "";
    public long FirstBytes { get; private set; }
    public bool Identical => _checks.Identical == true;
    public string? FirstDifference => _checks.FirstDifference;

    /// <summary>What the validator found. Empty also when it did not finish, which is in <see cref="FailedChecks"/>.</summary>
    public IReadOnlyList<string> Problems => _checks.Problems ?? new List<string>();

    /// <summary>Each check that could not be made, and why. Non-empty fails the run.</summary>
    public IReadOnlyList<string> FailedChecks => _checks.Failed;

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

    /// <summary>The run's verdict: in time, every check made, byte-identical, valid, every root captured, the document as it was, and a part equal to the whole.</summary>
    public bool Passed => TimedOut is null && _checks.Passed && RootFailures.Count == 0 && !ModifiedDocument && PartProblems.Count == 0;
    public int WarningCount { get; private set; }
    public int NodeCount { get; private set; }
    public int ShapeCount { get; private set; }
    public SortedDictionary<string, int> NodesByClass { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, int> NodesByArea { get; } = new(StringComparer.Ordinal);
    public long FirstCaptureMs { get; private set; }
    public long SecondCaptureMs { get; private set; }
    public long WriteMs { get; private set; }

    /// <summary>Memory just before the first capture.</summary>
    public MemoryUse MemoryBefore { get; private set; }

    /// <summary>Memory just after the first capture, which is still held then, as far as it is not on disk.</summary>
    public MemoryUse MemoryAfter { get; private set; }

    /// <param name="Managed">Bytes of managed memory in use after one collection. What waits for its finalizer still counts.</param>
    /// <param name="Private">Private bytes of the whole process, Revit included.</param>
    public readonly record struct MemoryUse(long Managed, long Private)
    {
        internal static MemoryUse Now()
        {
            GC.Collect();
            using var process = Process.GetCurrentProcess();
            return new MemoryUse(GC.GetTotalMemory(forceFullCollection: false), process.PrivateMemorySize64);
        }

        public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0} MB managed, {1} MB private", Managed >> 20, Private >> 20);
    }

    public long TotalMs { get; private set; }

    private const int Slowest = 25;
    private readonly CaptureTimings _timings = new();
    private readonly CaptureFileChecks _checks = new();
    private CaptureTimings? _unfinished;
    private TimeSpan? _limit;
    private string _earlierFiles = "";
    private List<string> _selected = new();
    private DocumentCapture? _whole;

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
        if (run.CaptureFirst(document, manifest, capturedUtc, partSize))
        {
            run.FirstBytes = new FileInfo(run.FirstPath).Length;
            var second = false;
            run._checks.Try("the second capture", () => second = run.CaptureSecond(document, manifest, capturedUtc));
            if (second)
                run._checks.Compare(run.FirstPath, run.SecondPath);

            run._checks.ReadBack(run.FirstPath);
            if (run._whole is not null && run.TimedOut is null)
                run._checks.Try("the selection", () => run.CheckPart(document, manifest, capturedUtc));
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

    private T? WithinLimit<T>(string which, CaptureTimings timings, Func<CancellationToken, T> capture) where T : class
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
    private bool CaptureFirst(Document document, ScopeManifest manifest, DateTime capturedUtc, int partSize)
    {
        MemoryBefore = MemoryUse.Now();
        var watch = Stopwatch.StartNew();
        var areas = new Dictionary<string, string>();
        var rootFailures = new List<string>();
        using var capture = WithinLimit("first", _timings, stop =>
            ProjectCapture.Capture(document, manifest, capturedUtc, NodeSpool.OnDisk(), _timings, out areas, out rootFailures, stop));
        FirstCaptureMs = watch.ElapsedMilliseconds;
        if (capture is null)
            return false;

        MemoryAfter = MemoryUse.Now();
        RootFailures = rootFailures;
        watch.Restart();
        capture.Save(FirstPath);
        WriteMs = watch.ElapsedMilliseconds;

        _checks.ValidateFile(FirstPath);
        WarningCount = capture.Envelope.Warnings.Count;
        NodeCount = capture.Nodes.Count;
        ShapeCount = capture.ShapeCount;
        var elements = new List<string>();
        foreach (var node in capture.Nodes.Outlines())
        {
            var className = node.Value.Class ?? "(none)";
            NodesByClass[className] = NodesByClass.TryGetValue(className, out var n) ? n + 1 : 1;
            var area = areas.TryGetValue(node.Key, out var a) ? a : "(none)";
            NodesByArea[area] = NodesByArea.TryGetValue(area, out var m) ? m + 1 : 1;
            if (area is not (ProjectCapture.GeometryArea or ProjectCapture.StubArea) && !CaptureDifference.NotElements.Contains(className))
                elements.Add(node.Key);
        }

        if (partSize > 0)
        {
            _checks.Try("choosing the selection", () =>
            {
                _selected = CaptureDifference.Spread(elements, partSize);
                _whole = CaptureDifference.WhatPartNeeds(capture.Nodes, _selected);
            });
        }

        return true;
    }

    /// <returns>Whether it was made within the limit.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool CaptureSecond(Document document, ScopeManifest manifest, DateTime capturedUtc)
    {
        var watch = Stopwatch.StartNew();
        var timings = new CaptureTimings();
        using var capture = WithinLimit("second", timings, stop =>
            ProjectCapture.Capture(document, manifest, capturedUtc, NodeSpool.OnDisk(), timings, out _, out _, stop));
        SecondCaptureMs = watch.ElapsedMilliseconds;
        if (capture is null)
            return false;

        capture.Save(SecondPath);
        return true;
    }

    /// <summary>Compare a part of the first capture with a capture of that part alone.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CheckPart(Document document, ScopeManifest manifest, DateTime capturedUtc)
    {
        manifest.Selection = new ScopeSelection { UniqueIds = _selected };
        try
        {
            var timings = new CaptureTimings();
            var failures = new List<string>();
            var part = WithinLimit("selection's", timings, stop =>
                ProjectCapture.Capture(document, manifest, capturedUtc, timings, out _, out failures, stop));
            if (part is null)
                return;

            PartProblems = failures.Concat(CaptureDifference.Part(_whole!, part, _selected)).ToList();
            PartSize = _selected.Count;
        }
        finally
        {
            manifest.Selection = null;
        }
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
        foreach (var line in _checks.Lines())
            report.AppendLine(line);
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
        report.AppendLine("memory        : " + MemoryBefore + " before the first capture; " + MemoryAfter + " after it");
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
}
