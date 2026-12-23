namespace sRvt.Explorer.Shapes;

/// <summary>Triangles between points in the plane: those of a polygon with holes, which can then be split and evened out.</summary>
/// <remarks>The sides of the polygon stay whole, so that the faces on both sides of an edge keep meeting there.</remarks>
internal sealed class Triangulation
{
    private readonly List<Uv> _points;
    private readonly List<(int A, int B, int C)> _triangles = [];

    /// <summary>A directed side -> the triangle that has it. The one across has it the other way round.</summary>
    private readonly Dictionary<(int, int), int> _sides = [];

    private Triangulation(IEnumerable<Uv> points) => _points = [.. points];

    public IReadOnlyList<Uv> Points => _points;

    /// <summary>All turn to the left.</summary>
    public IReadOnlyList<(int A, int B, int C)> Triangles => _triangles;

    /// <summary>True when the polygon crosses itself, so that the triangles cover it only roughly.</summary>
    public bool Rough { get; private set; }

    /// <summary>Twice the area inside a polygon; negative when it runs to the right.</summary>
    public static double Area(IReadOnlyList<Uv> polygon)
    {
        var sum = 0.0;
        for (var i = 1; i < polygon.Count - 1; i++) sum += (polygon[i] - polygon[0]).Cross(polygon[i + 1] - polygon[0]);
        return sum;
    }

    public static bool Holds(IReadOnlyList<Uv> polygon, Uv point)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (a, b) = (polygon[i], polygon[j]);
            if (a.V > point.V != b.V > point.V && point.U < (b.U - a.U) * (point.V - a.V) / (b.V - a.V) + a.U) inside = !inside;
        }

        return inside;
    }

    /// <param name="outer">Runs to the left. The points are numbered from the first of these to the last of the last hole.</param>
    /// <param name="holes">Run to the right.</param>
    public static Triangulation Of(IReadOnlyList<Uv> outer, IReadOnlyList<IReadOnlyList<Uv>> holes)
    {
        var result = new Triangulation(outer.Concat(holes.SelectMany(h => h)));
        var ring = Enumerable.Range(0, outer.Count).ToList();
        var from = outer.Count;
        var left = new List<List<int>>();
        foreach (var hole in holes)
        {
            left.Add(Enumerable.Range(from, hole.Count).ToList());
            from += hole.Count;
        }

        // From the right, so that a hole behind another one finds that already joined.
        left = [.. left.OrderByDescending(h => h.Max(i => result._points[i].U))];
        for (var i = 0; i < left.Count; i++) result.Join(ring, left[i], left.Skip(i + 1).ToList());
        result.Clip(ring);
        result.Even();
        return result;
    }

    private double Turn(int a, int b, int c) => (_points[b] - _points[a]).Cross(_points[c] - _points[a]);

    /// <summary>Cuts from the ring to a hole, so that both become one ring that runs along the cut twice.</summary>
    private void Join(List<int> ring, List<int> hole, List<List<int>> others)
    {
        var start = Enumerable.Range(0, hole.Count).MaxBy(i => _points[hole[i]].U);
        var from = hole[start];
        var walls = Sides(ring).Concat(Sides(hole)).Concat(others.SelectMany(Sides)).ToList();
        var candidates = Enumerable.Range(0, ring.Count).OrderBy(i => (_points[ring[i]] - _points[from]) is var d ? d.Dot(d) : 0);
        var at = -1;
        foreach (var i in candidates)
        {
            int before = ring[(i + ring.Count - 1) % ring.Count], corner = ring[i], after = ring[(i + 1) % ring.Count];
            var opens = Turn(before, corner, after) >= 0
                ? Turn(corner, after, from) >= 0 && Turn(before, corner, from) >= 0
                : Turn(corner, after, from) > 0 || Turn(before, corner, from) > 0;
            if (!opens || walls.Any(w => Crosses(from, corner, w.A, w.B))) continue;
            at = i;
            break;
        }

        if (at < 0) (at, Rough) = (candidates.First(), true);
        ring.InsertRange(at + 1, [.. hole.Skip(start), .. hole.Take(start), from, ring[at]]);
    }

    private static IEnumerable<(int A, int B)> Sides(List<int> ring) => ring.Select((a, i) => (a, ring[(i + 1) % ring.Count]));

    private bool Crosses(int a, int b, int c, int d)
    {
        if (a == c || a == d || b == c || b == d) return false;
        return Math.Sign(Turn(a, b, c)) * Math.Sign(Turn(a, b, d)) <= 0 && Math.Sign(Turn(c, d, a)) * Math.Sign(Turn(c, d, b)) <= 0;
    }

    /// <summary>Ear clipping: takes off one corner after another whose triangle holds no other corner.</summary>
    private void Clip(List<int> ring)
    {
        var at = 0;
        var missed = 0;
        while (ring.Count > 3)
        {
            at %= ring.Count;
            int a = ring[(at + ring.Count - 1) % ring.Count], b = ring[at], c = ring[(at + 1) % ring.Count];
            var forced = missed > ring.Count;
            if (forced || (Turn(a, b, c) > 0 && ring.TrueForAll(p => p == a || p == b || p == c || !Covers(a, b, c, p))))
            {
                if (forced) at = Best(ring);
                (a, b, c) = (ring[(at + ring.Count - 1) % ring.Count], ring[at], ring[(at + 1) % ring.Count]);
                Add(a, b, c);
                ring.RemoveAt(at);
                missed = 0;
                // Going on past the next corner gives fewer slivers than taking every ear from one place.
                at++;
                continue;
            }

            at++;
            missed++;
        }

        if (ring.Count == 3) Add(ring[0], ring[1], ring[2]);
    }

    /// <summary>With no ear left, the flattest corner costs least. A straight one is no fault.</summary>
    private int Best(List<int> ring)
    {
        double Size(int i) => Turn(ring[(i + ring.Count - 1) % ring.Count], ring[i], ring[(i + 1) % ring.Count]);
        var best = Enumerable.Range(0, ring.Count).MinBy(i => Math.Abs(Size(i)));
        if (Math.Abs(Size(best)) > 1e-9 * Math.Abs(Area(ring.Select(i => _points[i]).ToList()))) Rough = true;
        return best;
    }

    private bool Covers(int a, int b, int c, int p)
    {
        var at = _points[p];
        if (at == _points[a] || at == _points[b] || at == _points[c]) return false;
        return Turn(a, b, p) >= 0 && Turn(b, c, p) >= 0 && Turn(c, a, p) >= 0;
    }

    private void Add(int a, int b, int c)
    {
        if (a == b || b == c || c == a) return;
        _triangles.Add(default);
        Set(_triangles.Count - 1, a, b, c);
    }

    private void Set(int triangle, int a, int b, int c)
    {
        _triangles[triangle] = (a, b, c);
        _sides[(a, b)] = _sides[(b, c)] = _sides[(c, a)] = triangle;
    }

    /// <summary>The corner of a triangle that is on neither end of a side.</summary>
    private int Opposite(int triangle, int a, int b)
    {
        var (x, y, z) = _triangles[triangle];
        return x != a && x != b ? x : y != a && y != b ? y : z;
    }

    /// <summary>The sides that have a triangle on both sides, once each.</summary>
    public List<(int A, int B)> Inner() => [.. _sides.Keys.Where(s => s.Item1 < s.Item2 && _sides.ContainsKey((s.Item2, s.Item1)))];

    /// <summary>Exchanges the diagonals of pairs of triangles until the smallest angles are as large as they can be (Delaunay).</summary>
    public void Even()
    {
        var waiting = new Stack<(int A, int B)>(Inner());
        // Rounding could make two pairs exchange for ever.
        for (var left = 20 * waiting.Count + 100; left > 0 && waiting.TryPop(out var side); left--)
        {
            var (a, b) = side;
            if (!_sides.TryGetValue((a, b), out var one) || !_sides.TryGetValue((b, a), out var other)) continue;
            var (c, d) = (Opposite(one, a, b), Opposite(other, a, b));
            // The new diagonal must stay inside, and must not double one that is there.
            if (c == d || Turn(c, d, b) <= 0 || Turn(d, c, a) <= 0 || _sides.ContainsKey((c, d)) || _sides.ContainsKey((d, c)) || !InCircle(a, b, c, d)) continue;
            _sides.Remove((a, b));
            _sides.Remove((b, a));
            Set(one, c, d, b);
            Set(other, d, c, a);
            foreach (var next in new[] { (a, d), (d, b), (b, c), (c, a) }) waiting.Push(next);
        }
    }

    private bool InCircle(int a, int b, int c, int d)
    {
        var (p, q, r) = (_points[a] - _points[d], _points[b] - _points[d], _points[c] - _points[d]);
        var (pp, qq, rr) = (p.Dot(p), q.Dot(q), r.Dot(r));
        return pp * q.Cross(r) + qq * r.Cross(p) + rr * p.Cross(q) > 1e-9 * (pp + qq + rr) * (pp + qq + rr);
    }

    /// <summary>Puts a point in the middle of an inner side. Returns its number.</summary>
    public int SplitSide(int a, int b)
    {
        var (one, other) = (_sides[(a, b)], _sides[(b, a)]);
        var (c, d) = (Opposite(one, a, b), Opposite(other, a, b));
        var middle = _points.Count;
        _points.Add((_points[a] + _points[b]) * 0.5);
        _sides.Remove((a, b));
        _sides.Remove((b, a));
        Set(one, a, middle, c);
        Set(other, b, middle, d);
        Add(middle, b, c);
        Add(middle, a, d);
        return middle;
    }

    /// <summary>Puts a point in the middle of a triangle. Returns its number.</summary>
    public int SplitTriangle(int triangle)
    {
        var (a, b, c) = _triangles[triangle];
        var middle = _points.Count;
        _points.Add((_points[a] + _points[b] + _points[c]) * (1 / 3.0));
        Set(triangle, a, b, middle);
        Add(b, c, middle);
        Add(c, a, middle);
        return middle;
    }

    public bool HasSide(int a, int b) => _sides.ContainsKey((a, b)) && _sides.ContainsKey((b, a));

    public (int One, int Other) Beside(int a, int b) => (_sides[(a, b)], _sides[(b, a)]);
}
