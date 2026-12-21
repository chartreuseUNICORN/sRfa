using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using sRvt.Geometry;

namespace sRvt.Capture.Project;

/// <summary>Which elements a capture profile reads: every Nth by ascending id. Revit-free.</summary>
public static class ProfileSample
{
    /// <summary>About how many elements a profile reads.</summary>
    public const int Target = 1500;

    /// <summary>N: the smallest step that reads no more than <paramref name="target"/> of <paramref name="count"/> elements.</summary>
    public static int Step(int count, int target = Target)
    {
        if (target < 1) throw new ArgumentOutOfRangeException(nameof(target));
        return count <= target ? 1 : (count + target - 1) / target;
    }

    /// <summary>Whether the element at this position, counted from zero by ascending id, is read.</summary>
    public static bool Takes(int index, int step) => index % step == 0;
}

/// <summary>
/// How many elements of a document have geometry another element already had, judged by a cheap
/// fingerprint: per solid, its numbers of faces and edges, volume, area and the area of each face, and
/// for a geometry instance the id of its symbol. Equal fingerprints do not prove equal shapes; they are
/// a bound on what reusing the test of an earlier shape could save. Revit-free.
/// </summary>
public sealed class RepeatCount
{
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    /// <summary>Whether the pass ran.</summary>
    public bool Ran { get; set; }

    /// <summary>Whether the pass stopped at the time limit, so that the numbers cover part of the document.</summary>
    public bool TimedOut { get; set; }

    /// <summary>Elements looked at, types not included.</summary>
    public int Elements { get; private set; }

    /// <summary>Elements with at least one solid.</summary>
    public int ElementsWithSolids { get; private set; }

    public int DistinctFingerprints => _seen.Count;

    /// <summary>Elements with solids whose fingerprint an earlier element had.</summary>
    public int Repeated => ElementsWithSolids - DistinctFingerprints;

    /// <summary>The whole pass, in <see cref="Stopwatch"/> ticks.</summary>
    public long Ticks { get; set; }

    /// <summary>Count one element.</summary>
    /// <param name="fingerprint">Null for an element without solids.</param>
    public void Add(string? fingerprint)
    {
        Elements++;
        if (fingerprint is null)
            return;

        ElementsWithSolids++;
        _seen.Add(fingerprint);
    }

    public IEnumerable<string> Lines()
    {
        if (!Ran)
        {
            yield return "  not run";
            yield break;
        }

        if (TimedOut)
            yield return "  timed out: the numbers cover the elements read until then";
        yield return Line(Elements, "elements, types not included");
        yield return Line(ElementsWithSolids, "elements with solids");
        yield return Line(DistinctFingerprints, "distinct fingerprints (faces, edges, volume, area, face areas; symbol id of an instance)");
        yield return Line(Repeated, "elements with solids whose fingerprint an earlier element had");
        yield return string.Format(CultureInfo.InvariantCulture, "  {0,10:0} ms  time of the pass", GeometryStages.Ms(Ticks));

        static string Line(int value, string name) => string.Format(CultureInfo.InvariantCulture, "  {0,10}     {1}", value, name);
    }
}

/// <summary>
/// What a capture profile measured, and its report. Never part of a capture, and names no element: the
/// report may be pasted into a public issue. Revit-free.
/// </summary>
public sealed class CaptureProfileReport
{
    /// <summary>Classes listed in the first pass.</summary>
    public const int Classes = 25;

    /// <summary>Members listed in the first pass.</summary>
    public const int Members = 40;

    public DateTime StartedUtc { get; set; }

    /// <summary>All elements of the document, types included.</summary>
    public int Elements { get; set; }

    /// <summary>N of <see cref="ProfileSample"/>.</summary>
    public int Step { get; set; } = 1;

    /// <summary>How many elements the sample has, types included.</summary>
    public int Sampled { get; set; }

    /// <summary>The first pass: a capture of the sample, members and geometry, with the rebuild test.</summary>
    public CaptureTimings WithTest { get; } = new();

    public long FirstPassMs { get; set; }

    /// <summary>The second pass: the geometry of the sample again, without the rebuild test, by a new reader.</summary>
    public GeometryStages WithoutTest { get; } = new();

    /// <summary>The whole second pass, in <see cref="Stopwatch"/> ticks.</summary>
    public long SecondPassTicks { get; set; }

    /// <summary>The third pass: how often the same geometry comes back, over every element of the document.</summary>
    public RepeatCount Repeats { get; } = new();

    /// <summary>Roots that failed, and other failures the first pass reported.</summary>
    public List<string> Failures { get; set; } = new();

    /// <summary>Which pass reached the time limit. Null when none did.</summary>
    public string? TimedOut { get; set; }

    /// <summary>Whether <c>Document.IsModified</c> was another after the profile than before.</summary>
    public bool ModifiedDocument { get; set; }

    public long TotalMs { get; set; }

    /// <summary>Whether it finished and left the document as it was.</summary>
    public bool Passed => TimedOut is null && !ModifiedDocument;

    public string ToText()
    {
        var text = new StringBuilder();
        text.AppendLine("=== CAPTURE PROFILE ===");
        text.AppendLine("result        : " + (Passed ? "PASS" : "FAIL") + (TimedOut is null ? "" : "; timed out in " + TimedOut));
        text.AppendLine("started       : " + StartedUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC");
        text.AppendLine("document      : " + (ModifiedDocument
            ? "MODIFIED: Document.IsModified changed during the profile"
            : "not modified (Document.IsModified the same before and after)"));
        text.AppendLine(Invariant("sample        : one element in every {0} by ascending id (N = {0}): {1} of {2} elements, types included", Step, Sampled, Elements));
        text.AppendLine("scope         : every element in full (ScopeManifest.LoadWide), no capture file written");
        text.AppendLine(Invariant("elapsed ms    : first pass {0}, second pass {1:0}, total {2}", FirstPassMs, GeometryStages.Ms(SecondPassTicks), TotalMs));
        text.AppendLine("failures      : " + Failures.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var failure in Failures)
            text.AppendLine("  " + failure);

        foreach (var line in Estimate())
            text.AppendLine(line);

        text.AppendLine();
        text.AppendLine("=== first pass: members and geometry of the sample, rebuild test on ===");
        if (TimedOut is not null)
        {
            foreach (var line in WithTest.Progress())
                text.AppendLine(line);
        }

        foreach (var line in WithTest.Lines(Classes, Members))
            text.AppendLine(line);

        text.AppendLine();
        text.AppendLine("=== second pass: geometry of the sample again, rebuild test off, new reader ===");
        text.AppendLine("--- time in geometry by stage (own time; a stage inside another is not in it) ---");
        if (WithoutTest.IsEmpty)
        {
            text.AppendLine("  not run");
        }
        else
        {
            foreach (var line in WithoutTest.Lines(SecondPassTicks))
                text.AppendLine(line);
        }

        text.AppendLine();
        text.AppendLine("=== third pass: repeated geometry over every element, direct Revit calls only ===");
        foreach (var line in Repeats.Lines())
            text.AppendLine(line);

        return text.ToString();
    }

    /// <summary>
    /// The time of the sampled elements times N, and the rest of the first pass as it is: that part (collecting,
    /// categories, coverage) already went over the whole document.
    /// </summary>
    private IEnumerable<string> Estimate()
    {
        var members = WithTest.ClassTicks;
        var geometry = WithTest.Geometry.ElementTicks;
        var rest = Math.Max(0, FirstPassMs * Stopwatch.Frequency / 1000 - members - geometry);
        var withoutTest = WithoutTest.ElementTicks;

        yield return Invariant("--- ESTIMATE for the whole model: time of the sampled elements x N (N = {0}); not a measurement ---", Step);
        yield return Line("members", members, true);
        yield return Line("geometry, rebuild test on", geometry, true);
        yield return Line("geometry, rebuild test off", withoutTest, true);
        yield return Line("rest of the first pass, measured once, not scaled", rest, false);
        yield return Invariant("  {0,10:0} s     estimated capture, rebuild test on (members + geometry + rest)",
            Seconds((members + geometry) * Step + rest));

        string Line(string what, long ticks, bool scaled) => scaled
            ? Invariant("  {0,10:0} s     {1}: {2:0} ms sampled x {3}", Seconds(ticks * Step), what, GeometryStages.Ms(ticks), Step)
            : Invariant("  {0,10:0} s     {1}", Seconds(ticks), what);
    }

    /// <summary>The report of a profile that an exception ended.</summary>
    public static string Aborted(Exception exception, DateTime startedUtc) => string.Join(Environment.NewLine,
        "=== CAPTURE PROFILE ===",
        "result        : ABORTED: " + exception.GetType().FullName + ": " + exception.Message,
        "started       : " + startedUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC",
        exception.StackTrace ?? "");

    private static double Seconds(long ticks) => GeometryStages.Ms(ticks) / 1000.0;

    private static string Invariant(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
}
