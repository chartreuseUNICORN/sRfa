using System.Globalization;
using System.Text;

namespace sRvt.Explorer.Shapes;

/// <summary>Draws every shape of a capture and compares its volume and area with those that Revit measured.</summary>
/// <remarks>The report has counts and the names of Revit's types only, so that it can be passed on when the capture cannot.</remarks>
internal static class ShapeCheck
{
    private sealed class Tally
    {
        public int Shapes, Right, WithProblems, Off;
    }

    public static string Run(OpenCapture capture)
    {
        var hashes = capture.ShapeKeys();
        var (all, triangles, longest) = (new Tally(), 0L, 0.0);
        var byType = new SortedDictionary<string, Tally>(StringComparer.Ordinal);
        var problems = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var off = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var (summaries, failed) = (0, 0);
        var times = new List<double>();
        var slowest = "none";
        foreach (var hash in hashes)
        {
            if (capture.Shape(hash) is not { } shape || !ShapeMesher.CanDraw(shape))
            {
                summaries++;
                continue;
            }

            var clock = System.Diagnostics.Stopwatch.StartNew();
            ShapeMesh mesh;
            try
            {
                mesh = ShapeMesher.Mesh(shape);
            }
            catch (Exception ex)
            {
                // The shapes after it still count.
                failed++;
                problems[$"{ex.GetType().Name} while drawing"] = problems.GetValueOrDefault($"{ex.GetType().Name} while drawing") + 1;
                continue;
            }

            times.Add(clock.Elapsed.TotalMilliseconds);
            if (times[^1] > longest)
            {
                longest = times[^1];
                slowest = $"{shape.Solids.Sum(s => s.Faces.Count)} faces, {shape.Solids.Sum(s => s.Edges.Count)} edges, {mesh.Triangles.Count / 3} triangles, {string.Join(", ", shape.Summary?.FaceSurfaceTypes.Keys.Order(StringComparer.Ordinal) ?? Enumerable.Empty<string>())}";
            }

            triangles += mesh.Triangles.Count / 3;
            foreach (var (text, count) in mesh.Problems) problems[text] = problems.GetValueOrDefault(text) + count;
            // Meshes and curves have no part in what Revit measures of a shape.
            if (shape.Solids.Count == 0 || shape.Meshes.Count > 0 || shape.Summary is not { SurfaceArea: > 0 } summary) continue;
            foreach (var tally in summary.FaceSurfaceTypes.Keys.Select(t => byType.TryGetValue(t, out var known) ? known : byType[t] = new Tally()).Append(all))
            {
                tally.Shapes++;
                if (mesh.IsOff) tally.Off++;
                else if (mesh.Problems.Count > 0) tally.WithProblems++;
                else tally.Right++;
            }

            if (!mesh.IsOff) continue;
            // What the solids that are off have in common.
            var faces = shape.Solids.SelectMany(s => s.Faces).ToList();
            var kind = $"{string.Join(", ", summary.FaceSurfaceTypes.Keys.Order(StringComparer.Ordinal))}; volume {Part(Math.Abs(mesh.Volume()), Math.Abs(summary.Volume))}, area {Part(mesh.Area(), summary.SurfaceArea)}"
                + $"{(mesh.Problems.Count > 1 ? "; with another problem" : "")}{(shape.Solids.Count > 1 ? "; several solids" : "")}{(shape.Solids.Exists(s => s.Fallback is not null) ? "; Revit's triangles" : "")}"
                + $"{(shape.Solids.Exists(s => s.Kind != BRepKinds.Solid) ? "; open" : "")}{(faces.Exists(f => f.Loops.Count > 1) ? "; faces with several loops" : "")}";
            foreach (var trait in shape.Solids.SelectMany(Traits).Distinct().Order(StringComparer.Ordinal)) kind += "; " + trait;
            if (faces.Count != summary.FaceCount) kind += "; not all faces are in the capture";
            off[kind] = off.GetValueOrDefault(kind) + 1;
        }

        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"{hashes.Count} shapes: {summaries} with nothing to draw, {failed} failed, {triangles} triangles, {longest:F0} ms for the slowest");
        report.AppendLine(CultureInfo.InvariantCulture, $"Slowest: {slowest}. Shapes over 100 ms: {times.Count(t => t > 100)}, over 1 s: {times.Count(t => t > 1000)}");
        report.AppendLine("Solids by the surfaces in them: right (volume and area within 2 % of Revit's), off, right but with a part not exact");
        foreach (var (name, tally) in byType.Prepend(new KeyValuePair<string, Tally>("All", all)))
            report.AppendLine(CultureInfo.InvariantCulture, $"  {name,-22} {tally.Right,8} {tally.Off,8} {tally.WithProblems,8}   of {tally.Shapes}");
        report.AppendLine("Problems:");
        foreach (var (text, count) in problems) report.AppendLine(CultureInfo.InvariantCulture, $"  {count} times: {text}");
        report.AppendLine("Solids that are off:");
        foreach (var (text, count) in off.OrderByDescending(o => o.Value).Take(40)) report.AppendLine(CultureInfo.InvariantCulture, $"  {count} times: {text}");
        return report.ToString();
    }

    /// <summary>What is unusual in how the faces of a solid are recorded.</summary>
    private static IEnumerable<string> Traits(BRepDef solid)
    {
        var uses = solid.Faces.SelectMany(f => f.Loops).SelectMany(l => l.CoEdges).GroupBy(c => c.EdgeId).ToList();
        if (uses.Exists(u => u.Count() == 2 && u.First().Reversed == u.Last().Reversed)) yield return "neighbours that face different ways";
        if (uses.Exists(u => u.Count() > 2)) yield return "edges with more than two faces";
        if (solid.Faces.Exists(f => f.Loops.Exists(l => l.CoEdges.GroupBy(c => c.EdgeId).Any(g => g.Count() > 1)))) yield return "an edge twice in a loop";

        var ends = new Dictionary<int, (Vec From, Vec To)>();
        foreach (var edge in solid.Edges)
        {
            try
            {
                if (edge.Curve is { } curve && CurveForm.Of(Recorded.Of(curve)) is var form) ends[edge.Id] = (form.At(form.Start), form.At(form.End));
            }
            catch (NotDrawnException)
            {
                // Counted as a problem already.
            }
        }

        var (gap, turned, crossed, lost) = (false, false, false, 0.0);
        foreach (var face in solid.Faces)
        {
            foreach (var loop in face.Loops.Where(l => l.CoEdges.Count > 0 && l.CoEdges.TrueForAll(c => ends.ContainsKey(c.EdgeId))))
            {
                var ways = loop.CoEdges.Select(c => ends[c.EdgeId] is var e && c.Reversed ? (From: e.To, To: e.From) : e).ToList();
                gap |= ways.Select((w, i) => w.To.DistanceTo(ways[(i + 1) % ways.Count].From)).Max() > 1e-4;
                if (face.Surface is not { } surface || Recorded.Of(surface) is not { Type: "Plane" } plane || plane.Point("Normal") is not { } normal) continue;
                var twice = ways.Aggregate(Vec.Zero, (sum, w) => sum + (w.From - ways[0].From).Cross(w.To - ways[0].From));
                var along = (plane.Flag("OrientationMatchesParametricOrientation") ?? true) == face.OrientationMatchesSurface;
                if (face.Loops.Count == 1 && twice.Dot(normal) > 0 != along) turned = true;
                if (twice.Cross(normal).Length > 0.01 * twice.Length) crossed = true;
                lost += twice.Length / 2 * (face.Loops.Count == 1 ? 1 : 0);
            }
        }

        if (gap) yield return "a loop with a gap";
        if (turned) yield return "a loop that runs against its face";
        if (crossed) yield return "a loop that leaves its plane";
        if (solid.Faces.TrueForAll(f => f.Loops.Count == 1) && ShapeMesher.Mesh(new GeometryBlob { Solids = { solid } }).Area() is var drawn && Far(lost)) yield return "loops with another area than what is drawn";

        bool Far(double byLoops) => Math.Abs(byLoops - drawn) > 0.01 * drawn && solid.Edges.TrueForAll(e => e.Curve is { } c && Recorded.Of(c).Type == "Line");
    }

    /// <summary>In steps, so that the report has no measure of the model.</summary>
    private static string Part(double drawn, double measured) => (measured > 0 ? drawn / measured : 1) switch
    {
        < 0.5 => "less than half", < 0.9 => "10 to 50 % less", < 0.98 => "2 to 10 % less", <= 1.02 => "right",
        <= 1.1 => "2 to 10 % more", <= 2 => "10 to 100 % more", _ => "more than twice"
    };
}
