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

            longest = Math.Max(longest, clock.Elapsed.TotalMilliseconds);
            triangles += mesh.Triangles.Count / 3;
            foreach (var (text, count) in mesh.Problems) problems[text] = problems.GetValueOrDefault(text) + count;
            // Meshes and curves have no part in what Revit measures of a shape.
            if (shape.Solids.Count == 0 || shape.Meshes.Count > 0 || shape.Summary is not { Volume: not 0 } summary) continue;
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
            off[kind] = off.GetValueOrDefault(kind) + 1;
        }

        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"{hashes.Count} shapes: {summaries} with nothing to draw, {failed} failed, {triangles} triangles, {longest:F0} ms for the slowest");
        report.AppendLine("Solids by the surfaces in them: right (volume and area within 2 % of Revit's), off, right but with a part not exact");
        foreach (var (name, tally) in byType.Prepend(new KeyValuePair<string, Tally>("All", all)))
            report.AppendLine(CultureInfo.InvariantCulture, $"  {name,-22} {tally.Right,8} {tally.Off,8} {tally.WithProblems,8}   of {tally.Shapes}");
        report.AppendLine("Problems:");
        foreach (var (text, count) in problems) report.AppendLine(CultureInfo.InvariantCulture, $"  {count} times: {text}");
        report.AppendLine("Solids that are off:");
        foreach (var (text, count) in off.OrderByDescending(o => o.Value).Take(40)) report.AppendLine(CultureInfo.InvariantCulture, $"  {count} times: {text}");
        return report.ToString();
    }

    /// <summary>In steps, so that the report has no measure of the model.</summary>
    private static string Part(double drawn, double measured) => (measured > 0 ? drawn / measured : 1) switch
    {
        < 0.5 => "less than half", < 0.9 => "10 to 50 % less", < 0.98 => "2 to 10 % less", <= 1.02 => "right",
        <= 1.1 => "2 to 10 % more", <= 2 => "10 to 100 % more", _ => "more than twice"
    };
}
