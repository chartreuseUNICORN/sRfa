using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace sRvt.Capture.Project;

/// <summary>
/// Where the time of a capture goes, for the report of a run. Never part of a capture: two captures of one
/// document are the same bytes. Revit-free.
/// </summary>
public sealed class CaptureTimings
{
    private readonly Dictionary<string, Entry> _areas = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> _classes = new(StringComparer.Ordinal);
    private readonly Dictionary<(Type, string), Entry> _members = new();

    private int _read;
    private int _geometryRead;

    /// <summary>All elements of the document, types included.</summary>
    internal int Elements { get; set; }

    /// <summary>All elements of the document that are not types, when their geometry is read.</summary>
    internal int GeometryElements { get; set; }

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

    /// <summary>Lines of text: every area, then the <paramref name="slowest"/> classes and members.</summary>
    public IEnumerable<string> Lines(int slowest)
    {
        yield return "--- time by area ---";
        foreach (var line in Lines(_areas, a => a, int.MaxValue)) yield return line;
        yield return $"--- slowest classes (first {slowest}) ---";
        foreach (var line in Lines(_classes, c => c, slowest)) yield return line;
        yield return $"--- slowest members (first {slowest}) ---";
        foreach (var line in Lines(_members, m => m.Item1.FullName + "." + m.Item2, slowest)) yield return line;
    }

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
