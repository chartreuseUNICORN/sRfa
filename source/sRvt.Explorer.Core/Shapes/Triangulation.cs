namespace sRvt.Explorer.Shapes;

/// <summary>Triangles between points in the plane: those inside closed loops, which can then be split and evened out.</summary>
/// <remarks>The sides of the loops stay whole, so that the faces on both sides of an edge keep meeting there.</remarks>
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

    /// <summary>True when the loops cross, so that the triangles cover the inside only roughly.</summary>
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

    /// <summary>The triangles inside closed loops of points, which may touch themselves and each other.</summary>
    /// <param name="loops">Around the inside to the left, and around a hole in it to the right. The points are numbered from the first of the first loop.</param>
    /// <param name="deep">How far a loop may cross another before the triangles count as rough.</param>
    /// <remarks>
    /// All points become a Delaunay triangulation, the sides of the loops are forced into it, and those triangles stay that
    /// the loops go round. It is worked out on a grid of whole numbers, where no rounding can put a point on the wrong side.
    /// Where loops cross there is a new point, after those that were given.
    /// </remarks>
    public static Triangulation Of(IReadOnlyList<IReadOnlyList<Uv>> loops, double deep)
    {
        var result = new Triangulation(loops.SelectMany(l => l));
        new Grid(result, deep).Fill(loops.Select(l => l.Count));
        return result;
    }

    private sealed class Grid
    {
        private const long Size = 1L << 28; // with this, the products below fit

        private readonly Triangulation _of;
        private readonly double _step, _deep;
        private readonly Uv _low;
        private readonly int _given;
        private readonly List<(long X, long Y)> _at = [];
        private readonly Dictionary<(long, long), int> _known = [];

        /// <summary>For each point, a triangle that has it.</summary>
        private readonly List<int> _around = [];

        /// <summary>Sides that have to stay, from the lower number to the higher: how often loops run that way, less how often the other way.</summary>
        private readonly Dictionary<(int, int), int> _walls = [];
        private int _last, _left;

        public Grid(Triangulation of, double deep)
        {
            (_of, _given) = (of, of._points.Count);
            _low = new Uv(of._points.Min(p => p.U), of._points.Min(p => p.V));
            _step = Math.Max(Math.Max(of._points.Max(p => p.U) - _low.U, of._points.Max(p => p.V) - _low.V), 1e-9) / Size;
            _deep = deep / _step;
            _left = 100 * _given + 1000;
        }

        public void Fill(IEnumerable<int> counts)
        {
            foreach (var p in _of._points) _at.Add(Near(p));
            _around.AddRange(Enumerable.Repeat(-1, _given));
            // A frame around everything, so that every point is in a triangle.
            foreach (var (x, y) in new[] { (-Size, -Size), (2 * Size, -Size), (2 * Size, 2 * Size), (-Size, 2 * Size) })
            {
                _at.Add((x, y));
                _around.Add(-1);
                _of._points.Add(new Uv(_low.U + x * _step, _low.V + y * _step));
            }

            Put(-1, _given, _given + 1, _given + 2);
            Put(-1, _given, _given + 2, _given + 3);
            var same = new int[_given];
            for (var i = 0; i < _given; i++)
            {
                if (_known.TryGetValue(_at[i], out same[i])) continue;
                same[i] = _known[_at[i]] = i;
                Insert(i);
            }

            var first = 0;
            foreach (var count in counts)
            {
                for (var i = 0; i < count; i++) Force(same[first + i], same[first + (i + 1) % count], 1);
                first += count;
            }

            Keep();
        }

        private (long, long) Near(Uv p) => ((long)Math.Round((p.U - _low.U) / _step), (long)Math.Round((p.V - _low.V) / _step));

        /// <summary>Positive when c is to the left of the way from a to b.</summary>
        private long Turn(int a, int b, int c)
        {
            var (p, q, r) = (_at[a], _at[b], _at[c]);
            return (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
        }

        private bool InCircle(int a, int b, int c, int d)
        {
            var o = _at[d];
            var ((px, py), (qx, qy), (rx, ry)) = (From(a), From(b), From(c));
            return (Int128)(px * px + py * py) * (qx * ry - qy * rx) + (Int128)(qx * qx + qy * qy) * (rx * py - ry * px) + (Int128)(rx * rx + ry * ry) * (px * qy - py * qx) > 0;

            (long, long) From(int i) => (_at[i].X - o.X, _at[i].Y - o.Y);
        }

        /// <param name="triangle">-1 for a new one.</param>
        private void Put(int triangle, int a, int b, int c)
        {
            if (triangle < 0)
            {
                triangle = _of._triangles.Count;
                _of._triangles.Add(default);
            }

            _of.Set(triangle, a, b, c);
            _around[a] = _around[b] = _around[c] = triangle;
        }

        private void Insert(int p)
        {
            var at = Find(p);
            var (a, b, c) = _of._triangles[at];
            _last = at;
            var on = Turn(a, b, p) == 0 ? (a, b, c) : Turn(b, c, p) == 0 ? (b, c, a) : Turn(c, a, p) == 0 ? (c, a, b) : (-1, -1, -1);
            if (on.Item1 < 0)
            {
                Put(at, a, b, p);
                Put(-1, b, c, p);
                Put(-1, c, a, p);
                Even([(a, b), (b, c), (c, a)]);
                return;
            }

            (a, b, c) = on;
            var other = _of._sides[(b, a)];
            var d = _of.Opposite(other, a, b);
            var ways = Ways(a, b);
            if (ways != 0) Wall(a, b, -ways);
            _of._sides.Remove((a, b));
            _of._sides.Remove((b, a));
            Put(at, a, p, c);
            Put(-1, p, b, c);
            Put(other, b, p, d);
            Put(-1, p, a, d);
            if (ways != 0)
            {
                Wall(a, p, ways);
                Wall(p, b, ways);
            }

            Even([(b, c), (c, a), (a, d), (d, b)]);
        }

        /// <summary>The triangle that has a point in it or on a side, found by going towards it.</summary>
        private int Find(int p)
        {
            var at = _last;
            for (var step = 0; step <= _of._triangles.Count; step++)
            {
                var (a, b, c) = _of._triangles[at];
                var sides = new[] { (a, b), (b, c), (c, a) };
                var moved = false;
                // Not always the same side first, as that could go in a circle.
                for (var i = 0; i < 3 && !moved; i++)
                {
                    var (from, to) = sides[(i + step) % 3];
                    if (Turn(from, to, p) < 0) (at, moved) = (_of._sides[(to, from)], true);
                }

                if (!moved) return at;
            }

            return _of._triangles.FindIndex(t => Turn(t.A, t.B, p) >= 0 && Turn(t.B, t.C, p) >= 0 && Turn(t.C, t.A, p) >= 0);
        }

        private int Ways(int a, int b) => a < b ? _walls.GetValueOrDefault((a, b)) : -_walls.GetValueOrDefault((b, a));

        private void Wall(int a, int b, int ways)
        {
            var sum = Ways(a, b) + ways;
            if (sum == 0) _walls.Remove((Math.Min(a, b), Math.Max(a, b)));
            else _walls[(Math.Min(a, b), Math.Max(a, b))] = a < b ? sum : -sum;
        }

        private void Even(IEnumerable<(int, int)> sides)
        {
            var waiting = new Stack<(int A, int B)>(sides);
            while (waiting.TryPop(out var side))
            {
                var (a, b) = side;
                if (Ways(a, b) != 0 || !_of._sides.TryGetValue((a, b), out var one) || !_of._sides.TryGetValue((b, a), out var other)) continue;
                var (c, d) = (_of.Opposite(one, a, b), _of.Opposite(other, a, b));
                if (!InCircle(a, b, c, d)) continue;
                Exchange(a, b, c, d);
                foreach (var next in new[] { (a, d), (d, b), (b, c), (c, a) }) waiting.Push(next);
            }
        }

        /// <summary>Puts the side c to d in place of a to b.</summary>
        private void Exchange(int a, int b, int c, int d)
        {
            var (one, other) = (_of._sides[(a, b)], _of._sides[(b, a)]);
            _of._sides.Remove((a, b));
            _of._sides.Remove((b, a));
            Put(one, c, d, b);
            Put(other, d, c, a);
        }

        /// <summary>Makes the line between two points a side, or several where it meets other points or walls.</summary>
        private void Force(int from, int to, int ways)
        {
            var waiting = new Stack<(int A, int B, int Ways)>([(from, to, ways)]);
            while (waiting.TryPop(out var next))
            {
                var (a, b, n) = next;
                if (a == b) continue;
                // Each crossing moves lines by up to a step of the grid, which could make new ones for ever.
                if (_left-- < 0)
                {
                    _of.Rough = true;
                    return;
                }

                if (_of._sides.ContainsKey((a, b)))
                {
                    Wall(a, b, n);
                    continue;
                }

                var (crossed, stop) = Between(a, b);
                if (stop >= 0)
                {
                    waiting.Push((stop, b, n));
                    waiting.Push((a, stop, n));
                    continue;
                }

                var wall = crossed.FindIndex(s => Ways(s.A, s.B) != 0);
                if (wall >= 0)
                {
                    var (c, d) = crossed[wall];
                    var has = Ways(c, d);
                    Wall(c, d, -has);
                    var p = Meet(a, b, c, d);
                    foreach (var part in new[] { (c, p, has), (p, d, has), (p, b, n), (a, p, n) }) waiting.Push(part);
                    continue;
                }

                Open(a, b, crossed);
                Wall(a, b, n);
            }
        }

        /// <summary>The sides that the line crosses, or else the first point that is on it.</summary>
        private (List<(int A, int B)> Crossed, int Stop) Between(int a, int b)
        {
            var crossed = new List<(int, int)>();
            var (right, left) = (-1, -1);
            for (var at = _around[a]; right < 0;)
            {
                var (x, y, z) = _of._triangles[at];
                var (one, two) = x == a ? (y, z) : y == a ? (z, x) : (x, y);
                var (r, l) = (Turn(a, b, one), Turn(a, b, two));
                if (r == 0 && Ahead(one)) return (crossed, one);
                if (r < 0 && l > 0) (right, left) = (one, two);
                else at = _of._sides[(a, two)];
            }

            while (true)
            {
                crossed.Add((right, left));
                var next = _of.Opposite(_of._sides[(left, right)], right, left);
                if (next == b) return (crossed, -1);
                var side = Turn(a, b, next);
                if (side == 0) return (crossed, next);
                if (side > 0) left = next;
                else right = next;
            }

            bool Ahead(int p) => (Int128)(_at[p].X - _at[a].X) * (_at[b].X - _at[a].X) + (Int128)(_at[p].Y - _at[a].Y) * (_at[b].Y - _at[a].Y) > 0;
        }

        /// <summary>The point where two lines cross, which is new unless it is as good as one that is there.</summary>
        private int Meet(int a, int b, int c, int d)
        {
            double ca = Turn(a, b, c), da = Turn(a, b, d), ac = Turn(c, d, a), bc = Turn(c, d, b);
            var depth = Math.Min(Math.Min(Math.Abs(ca), Math.Abs(da)) / Length(a, b), Math.Min(Math.Abs(ac), Math.Abs(bc)) / Length(c, d));
            if (depth > _deep) _of.Rough = true;
            var part = ca / (ca - da);
            var at = ((long)Math.Round(_at[c].X + (_at[d].X - _at[c].X) * part), (long)Math.Round(_at[c].Y + (_at[d].Y - _at[c].Y) * part));
            if (_known.TryGetValue(at, out var known)) return known;
            var p = _at.Count;
            _at.Add(at);
            _around.Add(-1);
            _of._points.Add(new Uv(_low.U + at.Item1 * _step, _low.V + at.Item2 * _step));
            _known[at] = p;
            Insert(p);
            return p;

            double Length(int from, int to) => Math.Max(1, Math.Sqrt(Math.Pow(_at[to].X - _at[from].X, 2) + Math.Pow(_at[to].Y - _at[from].Y, 2)));
        }

        /// <summary>Exchanges sides that a line crosses until none does.</summary>
        private void Open(int a, int b, List<(int, int)> crossed)
        {
            var waiting = new Queue<(int A, int B)>(crossed);
            var made = new List<(int, int)>();
            while (waiting.TryDequeue(out var side))
            {
                var (x, y) = side;
                var (c, d) = (_of.Opposite(_of._sides[(x, y)], x, y), _of.Opposite(_of._sides[(y, x)], x, y));
                if (Turn(c, d, y) <= 0 || Turn(d, c, x) <= 0)
                {
                    waiting.Enqueue(side);
                    continue;
                }

                Exchange(x, y, c, d);
                if (c != a && c != b && d != a && d != b && Turn(a, b, c) > 0 != Turn(a, b, d) > 0) waiting.Enqueue((c, d));
                else if (!(c == a && d == b) && !(c == b && d == a)) made.Add((c, d));
            }

            Wall(a, b, 1);
            Even(made);
            Wall(a, b, -1);
        }

        /// <summary>Leaves the triangles that the loops go round, and takes the frame away.</summary>
        private void Keep()
        {
            var all = _of._triangles.ToList();
            var inside = new int?[all.Count];
            var waiting = new Stack<int>([_around[_given]]);
            inside[_around[_given]] = 0;
            while (waiting.TryPop(out var at))
            {
                var (a, b, c) = all[at];
                foreach (var (from, to) in new[] { (a, b), (b, c), (c, a) })
                {
                    if (!_of._sides.TryGetValue((to, from), out var next) || inside[next] is not null) continue;
                    inside[next] = inside[at] - Ways(from, to);
                    waiting.Push(next);
                }
            }

            _of._triangles.Clear();
            _of._sides.Clear();
            _of._points.RemoveRange(_given, 4);
            for (var i = 0; i < all.Count; i++)
            {
                if (inside[i] > 0) _of.Add(Number(all[i].A), Number(all[i].B), Number(all[i].C));
            }

            int Number(int point) => point < _given ? point : point - 4;
        }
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

    private double Turn(int a, int b, int c) => (_points[b] - _points[a]).Cross(_points[c] - _points[a]);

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
