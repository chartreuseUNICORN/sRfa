using System;
using System.Collections.Generic;
using System.Diagnostics;
using Autodesk.Revit.DB;
using sRvt.Geometry;
using sRvt.Reflection;

namespace sRvt.Capture.Project;

/// <summary>
/// Measures where the time of a capture goes on a sample of a document, in a few minutes where the capture
/// takes much longer. Writes nothing and changes nothing: a pure read, as <see cref="ProjectCapture"/> is.
/// </summary>
/// <remarks>
/// The first pass is the real capture, narrowed by <see cref="ScopeManifest.Selection"/> to the sample, so it
/// measures the same code. The second reads the geometry of the same elements without the rebuild test, by a
/// reader of its own: the capture always tests a full capture, and this does not change it.
/// </remarks>
public static class CaptureProfile
{
    /// <summary>How long each pass may take.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);

    /// <param name="document">The document to read.</param>
    /// <param name="manifest">What to read. Must have no selection of its own; it has none afterwards either.</param>
    /// <param name="target">About how many elements to read: see <see cref="ProfileSample"/>.</param>
    /// <param name="limit">How long each pass may take. Null for no limit.</param>
    public static CaptureProfileReport Run(Document document, ScopeManifest manifest, int target = ProfileSample.Target, TimeSpan? limit = null)
    {
        if (document is null) throw new ArgumentNullException(nameof(document));
        if (manifest is null) throw new ArgumentNullException(nameof(manifest));
        if (manifest.Selection is not null) throw new ArgumentException("The manifest has a selection of its own.", nameof(manifest));

        var report = new CaptureProfileReport { StartedUtc = DateTime.UtcNow };
        var total = Stopwatch.StartNew();
        var modified = document.IsModified;
        var capturedUtc = new DateTime(report.StartedUtc.Year, report.StartedUtc.Month, report.StartedUtc.Day,
            report.StartedUtc.Hour, report.StartedUtc.Minute, report.StartedUtc.Second, DateTimeKind.Utc);

        report.Elements = ProjectCapture.Count(document, geometry: false, out _);
        report.Step = ProfileSample.Step(report.Elements, target);
        var sample = Sample(document, report.Step);
        report.Sampled = sample.Count;

        if (FirstPass(document, manifest, sample, capturedUtc, report, limit))
            SecondPass(document, sample, report, limit);

        report.ModifiedDocument = document.IsModified != modified;
        report.TotalMs = total.ElapsedMilliseconds;
        return report;
    }

    /// <summary>The UniqueIds of every Nth element by ascending id, types included.</summary>
    private static List<string> Sample(Document document, int step)
    {
        var sample = new List<string>();
        var index = 0;
        foreach (var element in ProjectCapture.Everything(document))
        {
            if (ProfileSample.Takes(index++, step))
                sample.Add(Held.Call(element, e => e.UniqueId));
            GC.KeepAlive(element);
        }

        return sample;
    }

    /// <returns>Whether it finished within the limit.</returns>
    private static bool FirstPass(Document document, ScopeManifest manifest, List<string> sample, DateTime capturedUtc,
        CaptureProfileReport report, TimeSpan? limit)
    {
        var watch = Stopwatch.StartNew();
        manifest.Selection = new ScopeSelection { UniqueIds = sample };
        try
        {
            var failures = new List<string>();
            var capture = CaptureLimit.Run(limit, stop =>
                ProjectCapture.Capture(document, manifest, capturedUtc, report.WithTest, out _, out failures, stop));
            report.FirstPassMs = watch.ElapsedMilliseconds;
            if (capture is null)
            {
                report.TimedOut = "the first pass";
                return false;
            }

            report.Failures = failures;
            return true;
        }
        finally
        {
            manifest.Selection = null;
        }
    }

    /// <summary>The geometry of the sample, in the order of the capture, without the rebuild test.</summary>
    private static void SecondPass(Document document, List<string> sample, CaptureProfileReport report, TimeSpan? limit)
    {
        var wanted = new HashSet<string>(sample, StringComparer.Ordinal);
        var stages = report.WithoutTest;
        var reader = new GeometryReader(new GeometryReadOptions { TestRebuild = false }) { Stages = stages };
        var start = Stopwatch.GetTimestamp();
        var watch = Stopwatch.StartNew();
        using var collector = new FilteredElementCollector(document).WhereElementIsNotElementType();
        foreach (var element in collector)
        {
            if (limit is { } most && watch.Elapsed > most)
            {
                report.TimedOut = "the second pass";
                break;
            }

            try
            {
                if (!wanted.Contains(Held.Call(element, e => e.UniqueId)))
                    continue;

                var begun = Stopwatch.GetTimestamp();
                reader.Read(element);
                stages.Element(element.GetType().FullName!, Stopwatch.GetTimestamp() - begun);
            }
            catch (Exception)
            {
                // As in the capture, one element that cannot be read does not stop the rest. The reader itself throws nothing.
            }
            finally
            {
                GC.KeepAlive(element);
            }
        }

        report.SecondPassTicks = Stopwatch.GetTimestamp() - start;
    }
}
