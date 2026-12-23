using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using sRvt.Geometry;

namespace sRvt.Capture.Project;

/// <summary>
/// Where the time of a capture goes, and which numbers it recorded as 0, for the report of a run. Never part of
/// a capture: two captures of one document are the same bytes. Revit-free.
/// </summary>
public sealed class CaptureTimings
{
    private readonly Dictionary<string, Entry> _areas = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> _classes = new(StringComparer.Ordinal);
    private readonly Dictionary<(Type, string), Entry> _members = new();
    private readonly Dictionary<string, int> _zeroed = new(StringComparer.Ordinal);

    private int _read;
    private int _geometryRead;

    /// <summary>Where the time of the geometry area goes, stage by stage.</summary>
    public GeometryStages Geometry { get; } = new();

    /// <summary>
    /// Whether the geometry is timed stage by stage, which wraps every edge and every create in a clock reading.
    /// Off unless a profile asks for it: the areas and the counts are measured always.
    /// </summary>
    public bool StageGeometry { get; set; }

    /// <summary>What the geometry reader is given: <see cref="Geometry"/> when <see cref="StageGeometry"/> is on, else null, which measures nothing.</summary>
    public GeometryStages? GeometryToTime => StageGeometry ? Geometry : null;

    /// <summary>All elements of the document, types included.</summary>
    internal int Elements { get; set; }

    /// <summary>All elements of the document that are not types, when their geometry is read.</summary>
    internal int GeometryElements { get; set; }

    /// <summary>The waits of the capture for blocked finalizers. Null when there was none to measure.</summary>
    internal FinalizerWait? Finalizers { get; set; }

    internal void ElementRead() => _read++;

    internal void GeometryRead() => _geometryRead++;

    /// <summary>Time a part until the result is disposed, also when the part fails.</summary>
    internal IDisposable Measure(string area) => new Measurement(this, area);

    /// <summary>How far a capture came that did not finish.</summary>
    public IEnumerable<string> Progress()
    {
        yield return Line("members", _read, Elements) + " (those outside the scope count as left)";
        yield return Line("geometry", _geometryRead, GeometryElements);

        static string Line(string part, int read, int all) =>
            string.Format(CultureInfo.InvariantCulture, "  {0}: {1} of {2} elements read, {3} left", part, read, all, all - read);
    }

    /// <summary>Time one root, or a pass such as the geometry.</summary>
    internal void Area(string name, long ticks) => Add(_areas, name, ticks);

    /// <summary>Time one element with its parameters and everything read from it.</summary>
    internal void Class(string name, long ticks) => Add(_classes, name, ticks);

    /// <summary>Time one call. What is read from the value it gives is counted for the members of that value.</summary>
    internal void Member(Type type, string name, long ticks) => Add(_members, (type, name), ticks);

    /// <summary>
    /// Count a number that Revit had not set and that was recorded as 0, by its member or parameter. Here and not in
    /// the capture: another capture of the same document can find a real 0 there.
    /// </summary>
    internal void DoubleZeroed(string member) => _zeroed[member] = _zeroed.TryGetValue(member, out var count) ? count + 1 : 1;

    /// <summary>The time of an area, in <see cref="Stopwatch"/> ticks. Null when it was not measured.</summary>
    public long? AreaTicks(string name) => _areas.TryGetValue(name, out var entry) ? entry.Ticks : null;

    /// <summary>The time of all elements given to <see cref="Class"/>, in <see cref="Stopwatch"/> ticks.</summary>
    public long ClassTicks => _classes.Values.Sum(e => e.Ticks);

    /// <summary>
    /// Lines of text: every area, the waits for finalizers, the stages of the geometry, then the <paramref name="slowest"/>
    /// classes and members, and as many of the members with a number recorded as 0, if there are any.
    /// </summary>
    public IEnumerable<string> Lines(int slowest) => Lines(slowest, slowest);

    /// <summary>As <see cref="Lines(int)"/>, with as many classes and members as given.</summary>
    public IEnumerable<string> Lines(int classes, int members)
    {
        yield return "--- time by area ---";
        foreach (var line in Lines(_areas, a => a, int.MaxValue)) yield return line;
        if (Finalizers is not null) yield return Finalizers.Line();
        if (!Geometry.IsEmpty)
        {
            yield return "--- time in geometry by stage (own time; a stage inside another is not in it) ---";
            foreach (var line in Geometry.Lines(AreaTicks(GeometryArea))) yield return line;
        }

        yield return $"--- slowest classes (first {classes}) ---";
        foreach (var line in Lines(_classes, c => c, classes)) yield return line;
        yield return $"--- slowest members (first {members}) ---";
        foreach (var line in Lines(_members, m => m.Item1.FullName + "." + m.Item2, members)) yield return line;
        if (_zeroed.Count == 0) yield break;

        yield return $"--- numbers Revit had not set, recorded as 0 (first {members} of {_zeroed.Count} members) ---";
        foreach (var pair in _zeroed.OrderByDescending(z => z.Value).ThenBy(z => z.Key, StringComparer.Ordinal).Take(members))
            yield return string.Format(CultureInfo.InvariantCulture, "  {0,8} x  {1}", pair.Value, pair.Key);
    }

    /// <summary>The area <see cref="Geometry"/> is part of. As in <c>ProjectCapture</c>.</summary>
    internal const string GeometryArea = "geometry";

    private static IEnumerable<string> Lines<T>(Dictionary<T, Entry> entries, Func<T, string> name, int count) where T : notnull =>
        entries
            .Select(e => (Name: name(e.Key), e.Value))
            .OrderByDescending(e => e.Value.Ticks).ThenBy(e => e.Name, StringComparer.Ordinal)
            .Take(count)
            .Select(e => string.Format(CultureInfo.InvariantCulture, "  {0,10:0} ms  {1,8} x  {2}",
                e.Value.Ticks * 1000.0 / Stopwatch.Frequency, e.Value.Count, e.Name));

    private static void Add<T>(Dictionary<T, Entry> entries, T key, long ticks) where T : notnull
    {
        if (!entries.TryGetValue(key, out var entry))
            entries[key] = entry = new Entry();
        entry.Ticks += ticks;
        entry.Count++;
    }

    private sealed class Measurement(CaptureTimings timings, string area) : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();

        public void Dispose() => timings.Area(area, Stopwatch.GetTimestamp() - _start);
    }

    private sealed class Entry
    {
        public long Ticks;
        public int Count;
    }
}
