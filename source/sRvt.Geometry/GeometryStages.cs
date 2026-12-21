// Revit-free: compiled into tests/sRvt.Reflection.Tests as well.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace sRvt.Geometry;

/// <summary>
/// Where the time of reading geometry goes, stage by stage, for the report of a run. Never part of a
/// capture. A stage's time is its own: a stage entered inside another is not counted in the outer one,
/// so the stages add up to the time spent in any of them.
/// </summary>
/// <remarks>
/// A <c>GeometryReader</c> without one measures nothing: <c>Enter</c>
/// then returns a scope that does nothing. Not thread-safe.
/// </remarks>
public sealed class GeometryStages
{
    /// <summary><c>Element.get_Geometry</c> and walking its instances to the parts that hold objects.</summary>
    public const string Parts = "get_Geometry and parts";

    /// <summary>A part's own objects, and moving geometry that is under no instance to its corner.</summary>
    public const string PartObjects = "own objects of a part";

    /// <summary>Faces, edge loops and solids that are not in a nested stage.</summary>
    public const string SolidRest = "read solids (rest)";

    /// <summary>The surface of each face, with its NURBS form where needed.</summary>
    public const string Surfaces = "read surfaces";

    /// <summary>
    /// The edge loops of each face beside the two stages below: Revit's calls for loops, curves, their
    /// directions and the end points that key an edge, and the points of a curve whose record does not suffice.
    /// </summary>
    public const string Edges = "read edges: Revit calls (EdgeLoops, AsCurve, end points)";

    /// <summary>Reading a new edge's curve into its record.</summary>
    public const string EdgeCurve = "read edges: read curve";

    /// <summary>Recreating a new edge's curve from its record, to see whether the record suffices.</summary>
    public const string EdgeCheck = "read edges: check the record suffices";

    /// <summary>The material of each face and mesh, and the stubs of materials in a project capture.</summary>
    public const string Materials = "materials";

    /// <summary>Meshes, curves and points.</summary>
    public const string Free = "meshes and free objects";

    public const string Summary = "summary";
    public const string Canonicalize = "canonicalize";
    public const string ShapeHash = "shape hash";

    /// <summary>What reading one shape does beside its stages: the lookup of earlier tests, for one.</summary>
    public const string Shape = "shape (rest)";

    /// <summary>Testing a solid beside its stages: the original's volume and area, the face orders.</summary>
    public const string Test = "rebuild test (rest)";

    /// <summary>The rebuild test beside the stage below: the <c>BRepBuilder</c> calls, and the reads of what it gives.</summary>
    public const string Rebuild = "rebuild: BRepBuilder calls";

    /// <summary>Recreating every curve and surface of a solid from its record, for the rebuild test.</summary>
    public const string RebuildCreate = "rebuild: create surfaces and curves from the record";
    public const string SizeCheck = "size check";
    public const string DistanceCheck = "distance check";
    public const string Triangles = "fallback triangles";
    public const string Placement = "node placement and box";

    private readonly Dictionary<string, Entry> _stages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> _classes = new(StringComparer.Ordinal);
    private readonly List<(long Ticks, string Class)> _slowest = new();
    private readonly HashSet<string> _shapes = new(StringComparer.Ordinal);
    private readonly Stack<Entry> _open = new();
    private long _last;

    /// <summary>For tests: the clock, in <see cref="Stopwatch"/> ticks.</summary>
    internal Func<long> Clock { get; set; } = Stopwatch.GetTimestamp;

    /// <summary>Elements whose geometry was asked for.</summary>
    public int ElementsAsked { get; internal set; }

    /// <summary>Elements that gave at least one shape.</summary>
    public int ElementsWithShapes { get; internal set; }

    /// <summary>Different shape keys.</summary>
    public int DistinctShapes => _shapes.Count;

    /// <summary>Shapes whose key had been tested before, so that the earlier test stands for them.</summary>
    public int TestsReused { get; internal set; }

    /// <summary>Shapes that were tested, also again under a key whose earlier test did not suffice.</summary>
    public int ShapesTested { get; internal set; }

    public int Solids { get; internal set; }
    public int Faces { get; internal set; }

    /// <summary>Solids recorded with triangles, beside their exact form or instead of it.</summary>
    public int SolidsWithTriangles { get; internal set; }

    /// <summary>The time of all stages.</summary>
    public long Ticks => _stages.Values.Sum(e => e.Ticks);

    /// <summary>Whether anything was measured.</summary>
    public bool IsEmpty => _stages.Count == 0 && ElementsAsked == 0 && _classes.Count == 0;

    /// <summary>Start a stage, which lasts until the result is disposed. Null measures nothing.</summary>
    /// <param name="stages">Where to count it. Null for nothing.</param>
    /// <param name="stage">One of the constants of this class, or another name.</param>
    /// <param name="counted">Whether this counts as a call of the stage. Not for a stage resumed within one call.</param>
    public static GeometryStage Enter(GeometryStages? stages, string stage, bool counted = true) =>
        stages is null ? default : stages.Enter(stage, counted);

    private GeometryStage Enter(string stage, bool counted)
    {
        Charge();
        if (!_stages.TryGetValue(stage, out var entry))
            _stages[stage] = entry = new Entry();
        if (counted)
            entry.Count++;
        _open.Push(entry);
        return new GeometryStage(this);
    }

    internal void Exit()
    {
        Charge();
        _open.Pop();
    }

    /// <summary>Gives the time since the last change to the stage that is open.</summary>
    private void Charge()
    {
        var now = Clock();
        if (_open.Count > 0)
            _open.Peek().Ticks += now - _last;
        _last = now;
    }

    internal void ShapeRead(string key) => _shapes.Add(key);

    /// <summary>Time all of one element's geometry, by its class. Names no element.</summary>
    public void Element(string className, long ticks)
    {
        if (!_classes.TryGetValue(className, out var entry))
            _classes[className] = entry = new Entry();
        entry.Ticks += ticks;
        entry.Count++;

        // The first of equal times stays, so that the list does not depend on more than the times.
        if (_slowest.Count == SlowestElements && ticks <= _slowest[_slowest.Count - 1].Ticks)
            return;
        var at = _slowest.FindIndex(e => e.Ticks < ticks);
        _slowest.Insert(at < 0 ? _slowest.Count : at, (ticks, className));
        if (_slowest.Count > SlowestElements)
            _slowest.RemoveAt(_slowest.Count - 1);
    }

    /// <summary>The time of all elements given to <see cref="Element"/>.</summary>
    public long ElementTicks => _classes.Values.Sum(e => e.Ticks);

    private const int SlowestElements = 10;

    /// <summary>Lines of text: each stage with its share, the counts, then the slowest classes and elements.</summary>
    /// <param name="total">The time the stages are part of; the rest is a line "other". Null for none.</param>
    /// <param name="classes">How many classes to list.</param>
    public IEnumerable<string> Lines(long? total, int classes = 15)
    {
        var sum = Ticks;
        var whole = Math.Max(total ?? sum, sum);
        foreach (var stage in _stages.OrderByDescending(s => s.Value.Ticks).ThenBy(s => s.Key, StringComparer.Ordinal))
            yield return Line(stage.Value.Ticks, stage.Value.Count.ToString(CultureInfo.InvariantCulture), stage.Key);
        if (total is not null)
            yield return Line(whole - sum, "", "other (not in a stage)");
        yield return Line(whole, "", "total");

        yield return "  counts:";
        yield return Count("elements asked", ElementsAsked);
        yield return Count("elements with shapes", ElementsWithShapes);
        yield return Count("distinct shapes", DistinctShapes);
        yield return Count("shapes tested", ShapesTested);
        yield return Count("shapes whose test was reused", TestsReused);
        yield return Count("solids", Solids);
        yield return Count("faces", Faces);
        yield return Count("solids that needed triangles", SolidsWithTriangles);

        yield return $"  slowest classes (first {classes}):";
        foreach (var entry in _classes.OrderByDescending(c => c.Value.Ticks).ThenBy(c => c.Key, StringComparer.Ordinal).Take(classes))
            yield return string.Format(CultureInfo.InvariantCulture, "  {0,10:0} ms  {1,8} x  {2}", Ms(entry.Value.Ticks), entry.Value.Count, entry.Key);
        yield return $"  slowest elements (first {SlowestElements}):";
        foreach (var (ticks, className) in _slowest)
            yield return string.Format(CultureInfo.InvariantCulture, "  {0,10:0} ms  {1}", Ms(ticks), className);

        string Line(long ticks, string count, string name) => string.Format(CultureInfo.InvariantCulture,
            "  {0,10:0} ms  {1,8}{2}  {3,5:0.0} %  {4}", Ms(ticks), count, count.Length > 0 ? " x" : "  ",
            whole > 0 ? ticks * 100.0 / whole : 0.0, name);

        static string Count(string name, int value) => string.Format(CultureInfo.InvariantCulture, "  {0,10}     {1}", value, name);
    }

    /// <summary>Milliseconds of <see cref="Stopwatch"/> ticks.</summary>
    public static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private sealed class Entry
    {
        public long Ticks;
        public int Count;
    }
}

/// <summary>A stage of <see cref="GeometryStages"/> until it is disposed. The default one measures nothing.</summary>
public readonly struct GeometryStage : IDisposable
{
    private readonly GeometryStages? _stages;

    internal GeometryStage(GeometryStages stages) => _stages = stages;

    public void Dispose() => _stages?.Exit();
}
