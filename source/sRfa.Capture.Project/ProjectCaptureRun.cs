using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Autodesk.Revit.DB;

namespace sRfa.Capture.Project;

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
    public List<string> Problems { get; private set; } = new();

    /// <summary>Roots that threw, or yielded no nodes without being optional. Non-empty fails the run.</summary>
    public List<string> RootFailures { get; private set; } = new();

    /// <summary>The run's verdict: byte-identical, valid, and every root captured.</summary>
    public bool Passed => Identical && Problems.Count == 0 && RootFailures.Count == 0;
    public int WarningCount { get; private set; }
    public int NodeCount { get; private set; }
    public SortedDictionary<string, int> NodesByClass { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, int> NodesByArea { get; } = new(StringComparer.Ordinal);
    public long FirstCaptureMs { get; private set; }
    public long SecondCaptureMs { get; private set; }
    public long TotalMs { get; private set; }

    /// <summary>Run with the checked-in manifest and return the report text (the reflection-friendly entry point).</summary>
    public static string Run(Document document, string outputDirectory) =>
        Execute(document, outputDirectory, ScopeManifest.LoadDefault()).ToReport();

    public static ProjectCaptureRun Execute(Document document, string outputDirectory, ScopeManifest manifest)
    {
        var run = new ProjectCaptureRun();
        var total = Stopwatch.StartNew();
        var now = DateTime.UtcNow;
        var capturedUtc = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, DateTimeKind.Utc);

        Directory.CreateDirectory(outputDirectory);
        run.FirstPath = Path.Combine(outputDirectory, FirstFileName);
        run.SecondPath = Path.Combine(outputDirectory, SecondFileName);

        var watch = Stopwatch.StartNew();
        var first = ProjectCapture.Capture(document, manifest, capturedUtc, out var areas, out var rootFailures);
        run.RootFailures = rootFailures;
        run.FirstCaptureMs = watch.ElapsedMilliseconds;
        DocumentCaptureFile.Write(first, run.FirstPath);

        watch.Restart();
        var second = ProjectCapture.Capture(document, manifest, capturedUtc, out _, out _);
        run.SecondCaptureMs = watch.ElapsedMilliseconds;
        DocumentCaptureFile.Write(second, run.SecondPath);

        var firstBytes = File.ReadAllBytes(run.FirstPath);
        var secondBytes = File.ReadAllBytes(run.SecondPath);
        run.FirstBytes = firstBytes.LongLength;
        run.Identical = firstBytes.SequenceEqual(secondBytes);

        var firstText = Encoding.UTF8.GetString(firstBytes);
        if (!run.Identical)
            run.FirstDifference = FindFirstDifference(firstText, Encoding.UTF8.GetString(secondBytes));

        run.Problems = DocumentCaptureValidator.Validate(DocumentCaptureFile.Parse(firstText), firstText);
        run.WarningCount = first.Warnings.Count;
        run.NodeCount = first.Nodes.Count;
        foreach (var node in first.Nodes)
        {
            var className = node.Value.Class ?? "(none)";
            run.NodesByClass[className] = run.NodesByClass.TryGetValue(className, out var n) ? n + 1 : 1;
            var area = areas.TryGetValue(node.Key, out var a) ? a : "(none)";
            run.NodesByArea[area] = run.NodesByArea.TryGetValue(area, out var m) ? m + 1 : 1;
        }

        run.TotalMs = total.ElapsedMilliseconds;
        return run;
    }

    public string ToReport()
    {
        var report = new StringBuilder();
        report.AppendLine("=== PROJECT CAPTURE (double) ===");
        report.AppendLine("result        : " + (Passed ? "PASS" : "FAIL"));
        report.AppendLine("file          : " + FirstPath + " (" + FirstBytes.ToString(CultureInfo.InvariantCulture) + " bytes)");
        report.AppendLine("second        : " + SecondPath);
        report.AppendLine("byte-identical: " + (Identical ? "yes" : "no"));
        if (FirstDifference is not null)
            report.AppendLine("first diff    : " + FirstDifference);
        report.AppendLine("validator     : " + Problems.Count.ToString(CultureInfo.InvariantCulture) + " problems");
        foreach (var problem in Problems.Take(20))
            report.AppendLine("  " + problem);
        report.AppendLine("root failures : " + RootFailures.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var failure in RootFailures)
            report.AppendLine("  " + failure);
        report.AppendLine("warnings      : " + WarningCount.ToString(CultureInfo.InvariantCulture));
        report.AppendLine("elapsed ms    : first " + FirstCaptureMs + ", second " + SecondCaptureMs + ", total " + TotalMs);
        report.AppendLine("nodes         : " + NodeCount.ToString(CultureInfo.InvariantCulture));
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
