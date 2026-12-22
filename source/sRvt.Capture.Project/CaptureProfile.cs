using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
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
/// measures the same code, with <see cref="ScopeManifest.TestRebuild"/> on. The second reads the geometry of the
/// same elements without the rebuild test, by a reader of its own, as a capture does by default.
/// While the first two run, every first-chance exception of this thread is counted in the stage it was thrown in.
/// </remarks>
public static class CaptureProfile
{
    /// <summary>How long each pass may take.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);

    /// <param name="document">The document to read.</param>
    /// <param name="manifest">What to read. Must have no selection of its own; it has none afterwards either.</param>
    /// <param name="target">About how many elements to read: see <see cref="ProfileSample"/>.</param>
    /// <param name="limit">How long each pass may take. Null for no limit.</param>
    /// <param name="checkRepeats">Add a pass that reads every element's geometry with and without <see cref="GeometryReadOptions.RecogniseRepeats"/>.</param>
    public static CaptureProfileReport Run(Document document, ScopeManifest manifest, int target = ProfileSample.Target, TimeSpan? limit = null,
        bool checkRepeats = false)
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

        // Counted only on this thread, which is the one that reads: Revit's API is single-threaded.
        var thread = Environment.CurrentManagedThreadId;
        GeometryStages? counting = null;
        void Count(object? sender, FirstChanceExceptionEventArgs e)
        {
            if (Environment.CurrentManagedThreadId == thread)
                counting?.Exception(e.Exception.GetType().Name);
        }

        AppDomain.CurrentDomain.FirstChanceException += Count;
        try
        {
            counting = report.WithTest.Geometry;
            var finished = FirstPass(document, manifest, sample, capturedUtc, report, limit);
            counting = report.WithoutTest;
            if (finished)
                SecondPass(document, sample, report, limit);
            counting = null;
            if (finished)
            {
                ThirdPass(document, report.Repeats, limit);
                if (checkRepeats)
                    FourthPass(document, report.RepeatCheck, limit);
            }
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }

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
        var tested = manifest.TestRebuild;
        manifest.Selection = new ScopeSelection { UniqueIds = sample };
        manifest.TestRebuild = true;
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
            manifest.TestRebuild = tested;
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
        // Around the loop: going through every element of the document to find the sample is this pass's own cost.
        using var loop = GeometryStages.Enter(stages, SampleStage);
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

    /// <summary>The stage of the second pass beside the reader: the collector and finding the sample.</summary>
    internal const string SampleStage = "profile: collector and the sample (not reading)";

    /// <summary>Every element of the document by its geometry fingerprint: see <see cref="RepeatCount"/>.</summary>
    private static void ThirdPass(Document document, RepeatCount repeats, TimeSpan? limit)
    {
        repeats.Ran = true;
        var start = Stopwatch.GetTimestamp();
        var watch = Stopwatch.StartNew();
        // As the geometry reader asks for it.
        using var options = new Options { DetailLevel = ViewDetailLevel.Fine, IncludeNonVisibleObjects = false, ComputeReferences = false };
        using var collector = new FilteredElementCollector(document).WhereElementIsNotElementType();
        foreach (var element in collector)
        {
            if (limit is { } most && watch.Elapsed > most)
            {
                repeats.TimedOut = true;
                break;
            }

            string? fingerprint = null;
            var alive = new List<object>();
            try
            {
                if (element.get_Geometry(options) is { } root)
                {
                    var text = new StringBuilder();
                    if (Fingerprint(root, text, alive))
                        fingerprint = text.ToString();
                }
            }
            catch (Exception)
            {
                // An element whose geometry cannot be read counts as one without solids.
                fingerprint = null;
            }
            finally
            {
                GC.KeepAlive(alive);
                GC.KeepAlive(element);
            }

            repeats.Add(fingerprint);
        }

        repeats.Ticks = Stopwatch.GetTimestamp() - start;
    }

    /// <summary>
    /// Every element's geometry by two readers, one with <see cref="GeometryReadOptions.RecogniseRepeats"/>: their
    /// results must be the same, key and bytes. Without the rebuild test, which neither the fingerprint nor the
    /// key depends on.
    /// </summary>
    private static void FourthPass(Document document, RepeatCheck check, TimeSpan? limit)
    {
        check.Ran = true;
        var start = Stopwatch.GetTimestamp();
        var watch = Stopwatch.StartNew();
        var plain = new GeometryReader(new GeometryReadOptions { TestRebuild = false }) { Stages = check.Plain };
        var recognising = new GeometryReader(new GeometryReadOptions { TestRebuild = false, RecogniseRepeats = true }) { Stages = check.Recognising };
        using var collector = new FilteredElementCollector(document).WhereElementIsNotElementType();
        foreach (var element in collector)
        {
            if (limit is { } most && watch.Elapsed > most)
            {
                check.TimedOut = true;
                break;
            }

            try
            {
                // Each reader alone is timed. Writing what they gave as text, to compare it, is the check's own cost.
                var begun = Stopwatch.GetTimestamp();
                var first = plain.Read(element);
                check.PlainTicks += Stopwatch.GetTimestamp() - begun;
                begun = Stopwatch.GetTimestamp();
                var second = recognising.Read(element);
                check.RecognisingTicks += Stopwatch.GetTimestamp() - begun;
                begun = Stopwatch.GetTimestamp();
                check.Add(Text(first), Text(second));
                check.CompareTicks += Stopwatch.GetTimestamp() - begun;
            }
            catch (Exception)
            {
                // The reader throws nothing; serializing what it gives does not either.
            }
            finally
            {
                GC.KeepAlive(element);
            }
        }

        check.Ticks = Stopwatch.GetTimestamp() - start;

        // What a capture would write of the element's geometry: the node, its shapes, its problems.
        static string? Text(ElementGeometry read) => read.Node is null
            ? null
            : sRvt.Serialization.CanonicalJson.Serialize(read.Node) + "\n" +
              string.Join("\n", read.Blobs.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => b.Key + " " + sRvt.Serialization.CanonicalJson.Serialize(b.Value))) +
              "\n" + string.Join("\n", read.Problems);
    }

    /// <summary>Appends the fingerprint of a container's solids and instances, in Revit's order.</summary>
    /// <param name="alive">Receives every container and instance, which the caller holds until it is done: see <see cref="Held"/>.</param>
    /// <returns>Whether it has a solid, here or in an instance.</returns>
    private static bool Fingerprint(GeometryElement container, StringBuilder text, List<object> alive)
    {
        alive.Add(container);
        var any = false;
        foreach (var item in container)
        {
            alive.Add(item);
            switch (item)
            {
                case Solid solid:
                    var faces = Held.Call(solid, s => s.Faces);
                    alive.Add(faces);
                    if (Held.Call(faces, f => f.Size) == 0)
                        continue;

                    any = true;
                    var edges = Held.Call(solid, s => s.Edges);
                    alive.Add(edges);
                    text.Append("S ").Append(Held.Call(faces, f => f.Size)).Append(' ').Append(Held.Call(edges, e => e.Size))
                        .Append(' ').Append(Number(Held.Call(solid, s => s.Volume))).Append(' ').Append(Number(Held.Call(solid, s => s.SurfaceArea)));
                    foreach (Face face in faces)
                    {
                        alive.Add(face);
                        text.Append(' ').Append(Number(Held.Call(face, f => f.Area)));
                    }

                    text.Append('\n');
                    break;

                case GeometryInstance instance:
                    text.Append("I ").Append(SymbolId(instance)).Append(" {\n");
                    if (instance.GetSymbolGeometry() is { } symbol)
                        any |= Fingerprint(symbol, text, alive);
                    text.Append("}\n");
                    break;
            }
        }

        return any;
    }

    /// <summary>Nine significant digits: equal geometry in another place can differ in the last bits.</summary>
    private static string Number(double value) => value.ToString("G9", CultureInfo.InvariantCulture);

    private static long SymbolId(GeometryInstance instance)
    {
#if REVIT2023_OR_GREATER
        return CaptureContext.IdValue(Held.Call(instance.GetSymbolGeometryId(), i => i.SymbolId));
#else
        var symbol = instance.Symbol;
        var id = symbol is null ? -1 : CaptureContext.IdValue(symbol.Id);
        GC.KeepAlive(symbol);
        return id;
#endif
    }
}
