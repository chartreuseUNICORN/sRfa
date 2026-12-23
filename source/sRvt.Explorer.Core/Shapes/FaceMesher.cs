namespace sRvt.Explorer.Shapes;

/// <summary>Triangles for one face: the part of a surface inside closed loops of points.</summary>
/// <remarks>
/// The loops are taken into the two parameters of the surface, cut up there, and brought back. The points of the loops
/// come back exactly as they were given, so faces that share an edge have no gap between them.
/// </remarks>
internal sealed class FaceMesher
{
    private const int MostTriangles = 20_000;

    private readonly SurfaceForm _surface;
    private readonly Fineness _fineness;

    /// <summary>What the parameters are multiplied by, so that distances in them are about those on the surface.</summary>
    private Uv _scale;

    /// <summary>Whether the face looks to the side from which U to V turns to the left. Only asked of a face that ends in one of two tips.</summary>
    private readonly bool _outward;

    private FaceMesher(SurfaceForm surface, Fineness fineness, bool outward) => (_surface, _fineness, _outward) = (surface, fineness, outward);

    /// <summary>A place on the surface and the point there, which for the end of an edge is that of the edge.</summary>
    private readonly record struct Corner(Uv At, Vec Point);

    /// <param name="forms">The ways the surface may be meant.</param>
    /// <param name="loops">Points without a repeated last one. Seen from outside, the face is to the left of each.</param>
    /// <param name="outward">Whether the capture says that the face looks along the normal of its surface.</param>
    /// <returns>True when the triangles follow the face, false when they only stand in for it.</returns>
    public static bool Add(MeshBuilder mesh, IEnumerable<SurfaceForm> forms, IReadOnlyList<IReadOnlyList<Vec>> loops, bool outward, Fineness fineness)
    {
        var points = loops.SelectMany(l => l).ToList();
        if (points.Count < 2) throw new NotDrawnException("The capture has a face without a boundary.");
        var size = points.Max(p => p.DistanceTo(points[0]));
        SurfaceForm? best = null;
        var least = double.PositiveInfinity;
        // A few corners, and the middles of the longest sides: the ends of a straight edge can lie on a surface that it leaves.
        var step = Math.Max(1, points.Count / 24);
        var tests = points.Where((_, i) => i % step == 0)
            .Concat(loops.SelectMany(l => l.Select((p, i) => (From: p, To: l[(i + 1) % l.Count]))).OrderByDescending(s => s.From.DistanceTo(s.To)).Take(12).Select(s => (s.From + s.To) * 0.5)).ToList();
        foreach (var form in forms)
        {
            Uv? near = null;
            var off = 0.0;
            foreach (var point in tests)
            {
                near = form.Locate(point, near);
                off = Math.Max(off, form.At(near.Value).DistanceTo(point));
            }

            if (off < least) (best, least) = (form, off);
            // The middle of a side of a curve is off by that much on the right surface as well.
            if (off <= 2 * fineness.Distance) break;
        }

        if (best is null || !(least <= Math.Max(size * 0.01, fineness.Distance))) throw new NotDrawnException("The boundary of a face is not on its surface.");
        return new FaceMesher(best, fineness, outward).Add(mesh, loops, exchanged: false);
    }

    private bool Add(MeshBuilder mesh, IReadOnlyList<IReadOnlyList<Vec>> loops, bool exchanged)
    {
        var rings = new List<List<Corner>>();
        var turning = new List<(List<Corner> Ring, int Turns)>();
        foreach (var loop in loops)
        {
            var (ring, turns) = Unroll(loop);
            if (turns.V != 0)
            {
                if (exchanged || turns.U != 0) throw new NotDrawnException("A face goes round its surface in a way that the preview cannot draw yet.");
                return new FaceMesher(_surface.Exchanged(), _fineness, !_outward).Add(mesh, loops, exchanged: true);
            }

            if (turns.U == 0) rings.Add(ring);
            else turning.Add((ring, turns.U));
        }

        if (turning.Count > 0) rings.Insert(0, Band(turning, rings));
        SetScale(rings[0]);
        if (turning.Count == 0) rings = [.. rings.OrderByDescending(r => Math.Abs(Area(r)))];
        for (var i = 1; i < rings.Count; i++) rings[i] = MoveInto(rings[0], rings[i]);

        // Seen in the parameters the face can lie to the right of its boundary; it is then turned over, and back at the end.
        var over = Area(rings[0]) < 0;
        if (over) rings[0].Reverse();
        foreach (var hole in rings.Skip(1).Where(r => Area(r) > 0)) hole.Reverse();

        var cut = Triangulation.Of(Flat(rings[0]), rings.Skip(1).Select(Flat).ToList());
        var points = rings.SelectMany(r => r).Select(c => c.Point).ToList();
        if (_surface is not SurfaceForm.Flat) Refine(cut, points);

        var first = mesh.Count;
        var drawn = false;
        for (var i = 0; i < points.Count; i++) mesh.Vertex(points[i], _surface.Normal(Back(cut.Points[i])) * (over ? -1 : 1));
        foreach (var (a, b, c) in cut.Triangles)
        {
            // Those at a pole have no area, as several of their corners are the same point.
            if ((points[b] - points[a]).Cross(points[c] - points[a]).Length < 1e-14) continue;
            drawn = true;
            if (over) mesh.Triangle(first + a, first + c, first + b);
            else mesh.Triangle(first + a, first + b, first + c);
        }

        if (!drawn) throw new NotDrawnException("A face has no size.");
        return !cut.Rough;
    }

    // ---- the boundary in the parameters of the surface ----

    /// <summary>
    /// The loop in parameters that do not jump, and how often it goes round each. A pole, where every U is the same point,
    /// becomes a line from the U before it to the U after it.
    /// </summary>
    private (List<Corner> Ring, (int U, int V) Turns) Unroll(IReadOnlyList<Vec> loop)
    {
        var period = _surface.Period;
        var places = new Uv[loop.Count];
        Uv? near = null;
        for (var i = 0; i < loop.Count; i++) near = places[i] = _surface.Locate(loop[i], near);
        var pole = places.Select(p => _surface.IsPole(p.V)).ToArray();
        // Starting after a pole leaves none without a U before it.
        var start = Enumerable.Range(0, loop.Count).FirstOrDefault(i => !pole[i] && pole[(i + loop.Count - 1) % loop.Count]);
        if (pole.All(p => p)) throw new NotDrawnException("A face has no size.");
        if (pole[start]) start = Array.IndexOf(pole, false);

        var ring = new List<Corner>();
        var last = places[start];
        var tipped = false; // the last corner is at a pole
        for (var i = 0; i <= loop.Count; i++)
        {
            var index = (start + i) % loop.Count;
            var at = places[index];
            if (pole[index])
            {
                tipped = true;
                ring.Add(new Corner(at with { U = last.U, V = last.V + Nearest(at.V - last.V, period.V) }, loop[index]));
                continue;
            }

            // At the end this closes the loop, however far round it went on the way to the pole.
            at = tipped && i == loop.Count ? ring[0].At : last + new Uv(Nearest(at.U - last.U, period.U), Nearest(at.V - last.V, period.V));
            if (tipped && Math.Abs(at.U - ring[^1].At.U) > 1e-9) ring.AddRange(Level(ring[^1], at.U));
            tipped = false;
            last = at;
            if (i < loop.Count) ring.Add(new Corner(at, loop[index]));
        }

        return (ring, (Turns(last.U - ring[0].At.U, period.U), Turns(last.V - ring[0].At.V, period.V)));
    }

    /// <summary>A step made the shortest it can be by going round.</summary>
    private static double Nearest(double step, double period) => period > 0 ? step - Math.Round(step / period) * period : step;

    private static int Turns(double way, double period) => period > 0 ? (int)Math.Round(way / period) : 0;

    /// <summary>Corners along a pole, to but without its own. They are one point, and have a direction for each U.</summary>
    private IEnumerable<Corner> Level(Corner pole, double to)
    {
        var way = to - pole.At.U;
        var span = _surface.Period.U > 0 ? _surface.Period.U : _surface.High.U - _surface.Low.U;
        var parts = Math.Max(1, (int)Math.Ceiling(Math.Abs(way) / span * 32));
        return Enumerable.Range(1, parts).Select(i => pole with { At = pole.At with { U = pole.At.U + way * i / parts } });
    }

    /// <summary>Loops that go round the surface, as one ring: along one, across, back along the other and across again.</summary>
    private List<Corner> Band(List<(List<Corner> Ring, int Turns)> turning, List<List<Corner>> holes)
    {
        var period = _surface.Period.U;
        var forward = turning.Find(t => t.Turns == 1).Ring;
        var backward = turning.Find(t => t.Turns == -1).Ring;
        if (turning.Count > 2 || turning.Any(t => Math.Abs(t.Turns) != 1) || (turning.Count == 2 && (forward is null || backward is null)))
            throw new NotDrawnException("A face goes round its surface in a way that the preview cannot draw yet.");

        if (turning.Count == 1)
        {
            // Only a tip can close the other side. Where there are two, the boundary runs with the face to its left.
            var ring = forward ?? backward!;
            var v = ring.Average(c => c.At.V);
            var tips = _surface.Poles.OrderBy(p => Math.Abs(p - v)).ToList();
            if (tips.Count == 0) throw new NotDrawnException("A face goes round its surface and has no other side.");
            var tip = tips.Count == 1 ? tips[0] : (_outward ? forward is not null : forward is null) ? tips.Max() : tips.Min();
            var from = ring[0].At.U;
            var point = _surface.At(new Uv(from, tip));
            var way = forward is not null ? -1 : 1;
            var other = Enumerable.Range(0, 32).Select(i => new Corner(new Uv(from + way * period * i / 32, tip), point)).ToList();
            if (forward is null) forward = other;
            else backward = other;
        }

        var start = Enumerable.Range(0, forward!.Count).FirstOrDefault(i => !holes.Exists(h => Hits(h, forward[i].At.U)));
        var one = Along(forward, start, 1);
        var target = one[^1].At;
        var facing = Enumerable.Range(0, backward!.Count).MinBy(i => Math.Abs(Nearest(backward[i].At.U - target.U, period)));
        var two = Along(backward, facing, -1);
        var shift = Math.Round((target.U - two[0].At.U) / period) * period;
        two = [.. two.Select(c => c with { At = c.At with { U = c.At.U + shift } })];

        if (_surface.Period.V > 0)
        {
            // On a ring there are two ways from one loop to the other, and the face is to the left of both.
            var way = two[0].At.V - target.V;
            var around = way - Math.Floor(way / _surface.Period.V) * _surface.Period.V - (_outward ? 0 : _surface.Period.V) - way;
            two = [.. two.Select(c => c with { At = c.At with { V = c.At.V + around } })];
        }

        var seam = Seam(one[^1], two[0]);
        var back = seam.Select(c => c with { At = c.At with { U = c.At.U - period } }).Reverse();
        return [.. one, .. seam, .. two, .. back];

        // All of a loop from one corner, and that corner again one turn on.
        List<Corner> Along(List<Corner> ring, int from, int turns) =>
        [
            .. ring.Skip(from), .. ring.Take(from + 1).Select(c => c with { At = c.At with { U = c.At.U + turns * period } })
        ];

        bool Hits(List<Corner> hole, double u)
        {
            var (low, high) = (hole.Min(c => c.At.U), hole.Max(c => c.At.U));
            var margin = (high - low) * 0.05;
            return u - Math.Floor((u - low + margin) / period) * period <= high + margin;
        }
    }

    /// <summary>Points between two corners, for both sides of a cut.</summary>
    private List<Corner> Seam(Corner from, Corner to)
    {
        var way = to.At - from.At;
        var points = new Across(_surface, from.At, way).Sample(_fineness);
        // They are not spaced evenly, so each is found again on the surface.
        var last = from;
        return [.. points.Skip(1).Take(points.Count - 2).Select(p =>
        {
            var at = _surface.Locate(p, last.At);
            return last = new Corner(last.At + new Uv(Nearest(at.U - last.At.U, _surface.Period.U), Nearest(at.V - last.At.V, _surface.Period.V)), p);
        })];
    }

    private sealed class Across(SurfaceForm surface, Uv from, Uv way) : CurveForm
    {
        public override Vec At(double t) => surface.At(from + way * t);
    }

    /// <summary>A hole on a surface that goes round can be found a turn away from where the outline is.</summary>
    private List<Corner> MoveInto(List<Corner> outer, List<Corner> hole)
    {
        var outline = outer.Select(c => c.At).ToList();
        for (var ring = 0; ring <= 2; ring++)
        {
            foreach (var (i, j) in from i in Enumerable.Range(-ring, 2 * ring + 1) from j in Enumerable.Range(-ring, 2 * ring + 1) where Math.Max(Math.Abs(i), Math.Abs(j)) == ring select (i, j))
            {
                if ((i != 0 && _surface.Period.U == 0) || (j != 0 && _surface.Period.V == 0)) continue;
                var shift = new Uv(i * _surface.Period.U, j * _surface.Period.V);
                if (Triangulation.Holds(outline, hole[0].At + shift)) return [.. hole.Select(c => c with { At = c.At + shift })];
            }
        }

        return hole;
    }

    // ---- between flat and curved ----

    private void SetScale(List<Corner> ring)
    {
        // The middle of the outline, or its corners when that is a place where the surface has no width.
        var (low, high) = (new Uv(ring.Min(c => c.At.U), ring.Min(c => c.At.V)), new Uv(ring.Max(c => c.At.U), ring.Max(c => c.At.V)));
        var slopes = new[] { (low + high) * 0.5, low, high }.Select(_surface.Slopes).ToList();
        _scale = new Uv(Largest(slopes.Select(s => s.U.Length)), Largest(slopes.Select(s => s.V.Length)));

        static double Largest(IEnumerable<double> values) => values.Max() is > 0 and var most && double.IsFinite(most) ? most : 1;
    }

    private List<Uv> Flat(List<Corner> ring) => ring.Select(c => new Uv(c.At.U * _scale.U, c.At.V * _scale.V)).ToList();

    private double Area(List<Corner> ring) => Triangulation.Area(Flat(ring));

    private Uv Back(Uv flat) => new(flat.U / _scale.U, flat.V / _scale.V);

    /// <summary>Adds points inside the face until the triangles are as close to the surface as its edges are to theirs.</summary>
    private void Refine(Triangulation cut, List<Vec> points)
    {
        var normals = points.Select((_, i) => _surface.Normal(Back(cut.Points[i]))).ToList();
        // Sides of the boundary are fixed, so next to a coarse one the limit may never be met.
        for (var pass = 0; pass < 12 && cut.Triangles.Count < MostTriangles; pass++)
        {
            var touched = new HashSet<int>();
            var sides = cut.Inner().Where(s => Bends(s.A, s.B)).OrderByDescending(s => points[s.A].DistanceTo(points[s.B])).ToList();
            foreach (var (a, b) in sides)
            {
                if (!cut.HasSide(a, b)) continue;
                var (one, other) = cut.Beside(a, b);
                if (touched.Contains(one) || touched.Contains(other)) continue;
                touched.UnionWith([one, other, cut.Triangles.Count, cut.Triangles.Count + 1]);
                Place(cut.SplitSide(a, b));
            }

            if (sides.Count == 0)
            {
                for (var (i, count) = (0, cut.Triangles.Count); i < count; i++)
                {
                    var (a, b, c) = cut.Triangles[i];
                    var middle = _surface.At(Back((cut.Points[a] + cut.Points[b] + cut.Points[c]) * (1 / 3.0)));
                    var normal = (points[b] - points[a]).Cross(points[c] - points[a]).Unit();
                    if (Math.Abs((middle - points[a]).Dot(normal)) <= _fineness.Distance) continue;
                    touched.Add(i);
                    Place(cut.SplitTriangle(i));
                }
            }

            if (touched.Count == 0) return;
            cut.Even();
        }

        void Place(int added)
        {
            points.Add(_surface.At(Back(cut.Points[added])));
            normals.Add(_surface.Normal(Back(cut.Points[added])));
        }

        bool Bends(int a, int b)
        {
            var length = points[a].DistanceTo(points[b]);
            if (length < 1e-6) return false;
            var middle = _surface.At(Back((cut.Points[a] + cut.Points[b]) * 0.5));
            return middle.DistanceTo((points[a] + points[b]) * 0.5) > _fineness.Distance * 1.5 && OffLine(middle, points[a], points[b]) > _fineness.Distance * 1.5
                || normals[a].AngleTo(normals[b]) > 3.2 * _fineness.Turn;
        }

        static double OffLine(Vec point, Vec a, Vec b) => (point - a).Cross((b - a).Unit()).Length;
    }
}
