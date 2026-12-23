using System.Globalization;
using System.Text;

namespace sRvt.Explorer.Shapes;

/// <summary>Draws every shape of a capture and compares its volume and area with those that Revit measured.</summary>
/// <remarks>The report has counts and the names of Revit's types only, so that it can be passed on when the capture cannot.</remarks>
internal static class ShapeCheck
{
    /// <summary>As a part of what Revit measured. Sides of 32-gons take 0.6 % off a cylinder.</summary>
    private const double Allowed = 0.02;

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
            if (shape.Solids.Count == 0 || shape.Meshes.Count > 0 || shape.Summary is not { } summary) continue;
            var off = Far(Math.Abs(mesh.Volume()), Math.Abs(summary.Volume)) || Far(mesh.Area(), summary.SurfaceArea);
            foreach (var tally in summary.FaceSurfaceTypes.Keys.Select(t => byType.TryGetValue(t, out var known) ? known : byType[t] = new Tally()).Append(all))
            {
                tally.Shapes++;
                if (mesh.Problems.Count > 0) tally.WithProblems++;
                else if (off) tally.Off++;
                else tally.Right++;
            }
        }

        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"{hashes.Count} shapes: {summaries} with nothing to draw, {failed} failed, {triangles} triangles, {longest:F0} ms for the slowest");
        report.AppendLine("Solids by the surfaces in them: right (volume and area within 2 % of Revit's), off, with a part missing or not exact");
        foreach (var (name, tally) in byType.Prepend(new KeyValuePair<string, Tally>("All", all)))
            report.AppendLine(CultureInfo.InvariantCulture, $"  {name,-22} {tally.Right,8} {tally.Off,8} {tally.WithProblems,8}   of {tally.Shapes}");
        foreach (var (text, count) in problems) report.AppendLine(CultureInfo.InvariantCulture, $"  {count} times: {text}");
        return report.ToString();
    }

    private static bool Far(double drawn, double measured) => Math.Abs(drawn - measured) > Allowed * measured + 1e-4;
}
