using sRvt.Index;

namespace sRvt.Explorer;

/// <param name="Spaces">Spaces and rooms with a place in the model.</param>
/// <param name="Boxes">How many of them had only a box to test against.</param>
/// <param name="Same">Objects whose place gives a space that the capture records for them too.</param>
/// <param name="Different">Objects whose place gives only other spaces than the capture records.</param>
/// <param name="Outside">Objects that the capture puts in a space, and that are in none by their place.</param>
/// <param name="Added">Objects without a recorded space that are in one by their place.</param>
/// <param name="Levels">Objects without a recorded level that got the one below them.</param>
internal sealed record ContainmentCheck(int Spaces, int Boxes, int Same, int Different, int Outside, int Added, int Levels);

/// <summary>Works out what the capture does not record from where objects are: the space or room they are in, and their level.</summary>
internal static class Containment
{
    private const string Db = "Autodesk.Revit.DB.";

    /// <summary>What has no place in a space: spaces themselves, and what stands for data.</summary>
    private static readonly string[] Placeless =
        [Db + "SpatialElement", Db + "ElementType", Db + "Family", Db + "View", Db + "DatumPlane", Db + "MEPSystem", Db + "Material", Db + "Mechanical.Zone", Db + "Zone",
         // What bounds rooms and is in none, and what other elements are drawn with.
         Db + "Wall", Db + "Analysis.EnergyAnalysisSurface", Db + "Sketch", Db + "CurveElement", Db + "Dimension"];

    /// <summary>Along a line, so that a duct through three rooms is in all three. Not at the ends, which are in walls.</summary>
    private static readonly double[] Along = [0.02, 0.26, 0.5, 0.74, 0.98];

    /// <summary>Feet. What stands on a floor can start a little below the level.</summary>
    private const double UnderLevel = 0.5;

    /// <param name="capture">The capture.</param>
    /// <param name="is">Whether an object is of a class or one that derives from it.</param>
    /// <param name="recorded">What the capture says an object is related to, by the kind of relation.</param>
    /// <param name="add">Takes what was worked out: the object, the kind, the space or level.</param>
    public static ContainmentCheck Find(OpenCapture capture, Func<ObjectRow, string, bool> @is,
        Func<string, string, IReadOnlyCollection<string>> recorded, Action<string, string, string> add)
    {
        var boxes = capture.Boxes();
        var spaces = new List<SpaceVolume>();
        foreach (var box in boxes)
        {
            if (capture.Row(box.Key) is { } row && @is(row, Db + "SpatialElement"))
                spaces.Add(SpaceVolume.Of(box.Key, box.Min, box.Max, capture.Node(box.Key)?.Geometry, capture.Shape));
        }

        // The smallest first: a room inside another is the closer answer.
        spaces.Sort((a, b) => a.Size.CompareTo(b.Size));
        // Rooms and spaces fill the same volume, so an object is in one of each class.
        var kinds = spaces.GroupBy(s => capture.Row(s.Key)!.Class, StringComparer.Ordinal).Select(g => g.ToList()).ToList();
        var phases = spaces.ToDictionary(s => s.Key, s => recorded(s.Key, GraphRelations.Phase).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var levels = Levels(capture, @is);
        var lines = Lines(capture);

        int same = 0, different = 0, outside = 0, added = 0, leveled = 0;
        foreach (var box in boxes)
        {
            // What is drawn in a view is over a room on paper, and not in it.
            if (capture.Row(box.Key) is not { } row || Placeless.Any(c => @is(row, c)) || recorded(box.Key, GraphRelations.View).Count > 0)
                continue;

            if (levels.Count > 0 && recorded(box.Key, GraphRelations.Level).Count == 0
                && levels.FindLast(l => l.Z <= box.Min.Z + UnderLevel).Key is { } level)
            {
                add(box.Key, GraphRelations.Level, level);
                leveled++;
            }

            if (spaces.Count == 0)
                continue;
            var mine = recorded(box.Key, GraphRelations.Phase);
            var found = Points(box, lines).SelectMany(p => kinds.Select(k => In(k, p))).OfType<string>().Distinct().ToList();
            var known = recorded(box.Key, GraphRelations.Space);
            if (known.Count == 0)
                added += found.Count > 0 ? 1 : 0;
            else if (found.Count == 0)
                outside++;
            else if (found.Exists(known.Contains))
                same++;
            else
                different++;

            // Revit's own answer stands, where it has one: it uses the point that the family names for this. A line has more.
            if (known.Count == 0 || lines.ContainsKey(box.Key))
            {
                foreach (var space in found.Where(s => !known.Contains(s)))
                    add(box.Key, GraphRelations.Space, space);
            }

            // Rooms of two phases can fill the same place. One that has a phase in common with the object comes first.
            string? In(List<SpaceVolume> all, (double, double, double) point)
            {
                string? other = null;
                foreach (var space in all)
                {
                    if (!space.Holds(point) || (!lines.ContainsKey(box.Key) && !Fits(box, space)))
                        continue;
                    if (mine.Count == 0 || phases[space.Key].Overlaps(mine))
                        return space.Key;
                    other ??= space.Key;
                }

                return other;
            }
        }

        return new ContainmentCheck(spaces.Count, spaces.Count(s => !s.Exact), same, different, outside, added, leveled);
    }

    private static IEnumerable<(double X, double Y, double Z)> Points(IndexedBox box, Dictionary<string, ((double X, double Y, double Z) From, (double X, double Y, double Z) To)> lines)
    {
        if (!lines.TryGetValue(box.Key, out var line))
            return [((box.Min.X + box.Max.X) / 2, (box.Min.Y + box.Max.Y) / 2, (box.Min.Z + box.Max.Z) / 2)];
        var (a, b) = line;
        return Along.Select(t => (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t));
    }

    /// <summary>The middle of a floor or a linked model can be in a room that is far smaller than it.</summary>
    private static bool Fits(IndexedBox box, SpaceVolume space) =>
        box.Max.X - box.Min.X <= space.Max.X - space.Min.X && box.Max.Y - box.Min.Y <= space.Max.Y - space.Min.Y;

    /// <summary>Levels by height, the lowest first. By the height above the origin of the model, which the coordinates of boxes are in too.</summary>
    private static List<(double Z, string? Key)> Levels(OpenCapture capture, Func<ObjectRow, string, bool> @is)
    {
        var heights = capture.Numbers("ProjectElevation");
        return capture.Rows.Where(r => heights.ContainsKey(r.Key) && @is(r, Db + "Level")).Select(r => (heights[r.Key], (string?)r.Key)).OrderBy(l => l.Item1).ToList();
    }

    /// <summary>The objects that run along a straight line, such as ducts and pipes, and its ends.</summary>
    private static Dictionary<string, ((double X, double Y, double Z) From, (double X, double Y, double Z) To)> Lines(OpenCapture capture)
    {
        var ends = (from end in new[] { "0", "1" } from axis in new[] { "X", "Y", "Z" } select capture.Numbers($"Location.Curve.GetEndPoint['{end}'].{axis}")).ToArray();
        // The chord of an arc or a spline can be in another room.
        var types = capture.Types("Location.Curve");
        return ends[0].Keys.Where(k => types.GetValueOrDefault(k) == Db + "Line" && Array.TrueForAll(ends, e => e.ContainsKey(k)))
            .ToDictionary(k => k, k => ((ends[0][k], ends[1][k], ends[2][k]), (ends[3][k], ends[4][k], ends[5][k])), StringComparer.Ordinal);
    }
}
