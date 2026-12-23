namespace sRvt.Explorer.Shapes;

/// <summary>A surface as a function of two parameters.</summary>
/// <remarks>
/// The parameters are those that suit the drawing. They need not run as Revit's do, because which side of a face is
/// out comes from the direction of its boundary.
/// </remarks>
internal abstract class SurfaceForm
{
    public const double Tiny = 1e-7; // feet

    /// <summary>Where the parameters start and end. Infinite where the surface has no end.</summary>
    public Uv Low { get; protected init; } = new(double.NegativeInfinity, double.NegativeInfinity);

    public Uv High { get; protected init; } = new(double.PositiveInfinity, double.PositiveInfinity);

    /// <summary>What each parameter goes round by; 0 for one that does not.</summary>
    public Uv Period { get; protected init; }

    /// <summary>Values of V at which the surface is one point for every U, such as the tip of a cone.</summary>
    public IReadOnlyList<double> Poles { get; protected init; } = [];

    /// <summary>Whether it is made of straight lines along V, as a cylinder is.</summary>
    public virtual bool IsStraight => false;

    public abstract Vec At(Uv at);

    /// <summary>The parameters of the point of the surface nearest to a point.</summary>
    /// <param name="near">Where to look first.</param>
    public abstract Uv Locate(Vec point, Uv? near);

    public bool IsPole(double v) => Poles.Any(p => Along(new Uv(0, p), new Uv(0, v)) < 1e-6);

    /// <summary>How far the surface moves for one unit of U and of V.</summary>
    public (Vec U, Vec V) Slopes(Uv at)
    {
        const double Step = 1e-5;
        return (Slope(new Uv(Step, 0), at.U, Low.U, High.U, Period.U), Slope(new Uv(0, Step), at.V, Low.V, High.V, Period.V));

        Vec Slope(Uv step, double value, double low, double high, double period)
        {
            var size = double.IsFinite(high - low) ? Math.Max(high - low, 1e-9) : 1;
            var (back, on) = (at - step * size, at + step * size);
            if (period == 0 && value - Step * size < low) back = at;
            if (period == 0 && value + Step * size > high) on = at;
            var width = on - back;
            return (At(on) - At(back)) * (1 / (width.U + width.V));
        }
    }

    /// <summary>The direction out of the surface, on the side from which U to V turns to the left.</summary>
    public virtual Vec Normal(Uv at)
    {
        var (u, v) = Slopes(at);
        var normal = u.Cross(v);
        if (normal.Length > 1e-9 * u.Length * v.Length && normal.Length > 0 && !IsPole(at.V)) return normal.Unit();

        // At the tip of a cone there is none, but there is one next to it.
        var span = double.IsFinite(High.V - Low.V) ? High.V - Low.V : 1;
        foreach (var step in new[] { 1e-3, -1e-3 })
        {
            var v2 = at.V + step * span;
            if (v2 < Low.V || v2 > High.V) continue;
            (u, v) = Slopes(at with { V = v2 });
            if (u.Cross(v).Length > 0) return u.Cross(v).Unit();
        }

        return Vec.Zero;
    }

    private double Along(Uv a, Uv b) => At(a).DistanceTo(At(b));

    /// <summary>The ways in which a record may be meant. The one that its boundary lies on is right.</summary>
    public static IEnumerable<SurfaceForm> Of(PrimitiveDef primitive)
    {
        var surface = Recorded.Of(primitive);
        // A surface that Revit's builder does not take has this beside its own members.
        var nurbs = surface.Child("GetNurbsSurfaceDataForSurface") ?? surface.Child("NurbsData");
        switch (surface.Type)
        {
            case "Plane": return [new Flat(surface.NeedPoint("Origin"), surface.NeedPoint("Normal"), surface.Point("XVec"))];
            case "CylindricalSurface": return [new Cone(Frame.Of(surface), surface.NeedNumber("Radius"), null)];
            case "ConicalSurface": return [new Cone(Frame.Of(surface), 0, surface.NeedNumber("HalfAngle"))];
            case "RevolvedSurface": return [Revolved.Of(surface)];
            case "RuledSurface": return Ruled.Of(surface);
            default: return nurbs is { } data ? Patch.Of(data) : throw new NotDrawnException($"The preview cannot draw a {surface.Type} yet.");
        }
    }

    /// <summary>The same surface with its parameters exchanged, for a face that goes round the other way.</summary>
    public SurfaceForm Exchanged() => new Exchange(this);

    protected readonly record struct Frame(Vec Origin, Vec X, Vec Y, Vec Axis)
    {
        public static Frame Of(Recorded surface)
        {
            var axis = surface.NeedPoint("Axis").Unit();
            var x = surface.Point("XDir")?.Unit() ?? axis.Perpendicular();
            return new Frame(surface.NeedPoint("Origin"), x, surface.Point("YDir")?.Unit() ?? axis.Cross(x), axis);
        }

        public Vec Out(Vec local) => Origin + X * local.X + Y * local.Y + Axis * local.Z;

        public Vec In(Vec point)
        {
            var from = point - Origin;
            return new Vec(from.Dot(X), from.Dot(Y), from.Dot(Axis));
        }
    }

    private sealed class Exchange : SurfaceForm
    {
        private readonly SurfaceForm _of;

        public Exchange(SurfaceForm of) => (_of, Low, High, Period) = (of, Flip(of.Low), Flip(of.High), Flip(of.Period));

        private static Uv Flip(Uv at) => new(at.V, at.U);

        public override Vec At(Uv at) => _of.At(Flip(at));

        public override Uv Locate(Vec point, Uv? near) => Flip(_of.Locate(point, near is { } n ? Flip(n) : null));
    }

    /// <summary>A plane.</summary>
    public sealed class Flat : SurfaceForm
    {
        private readonly Vec _origin, _x, _y, _normal;

        public Flat(Vec origin, Vec normal, Vec? x)
        {
            (_origin, _normal) = (origin, normal.Unit());
            _x = x?.Unit() ?? _normal.Perpendicular();
            _y = _normal.Cross(_x);
        }

        public override Vec At(Uv at) => _origin + _x * at.U + _y * at.V;

        public override Uv Locate(Vec point, Uv? near) => new((point - _origin).Dot(_x), (point - _origin).Dot(_y));

        public override Vec Normal(Uv at) => _normal;
    }

    /// <summary>A cone with its tip at the origin, or a cylinder. U is the angle.</summary>
    private sealed class Cone : SurfaceForm
    {
        private readonly Frame _frame;
        private readonly double _radius, _widens, _rises;

        /// <param name="halfAngle">Between the axis and the side. Null for a cylinder.</param>
        public Cone(Frame frame, double radius, double? halfAngle)
        {
            (_frame, _radius) = (frame, radius);
            (_widens, _rises) = halfAngle is { } angle ? Math.SinCos(angle) : (0, 1);
            Period = new Uv(Math.Tau, 0);
            if (halfAngle is not null) Poles = [0];
        }

        public override bool IsStraight => true;

        public override Vec At(Uv at)
        {
            var (sin, cos) = Math.SinCos(at.U);
            var radius = _radius + _widens * at.V;
            return _frame.Out(new Vec(radius * cos, radius * sin, _rises * at.V));
        }

        public override Uv Locate(Vec point, Uv? near)
        {
            var local = _frame.In(point);
            var v = local.Z / _rises;
            var side = _radius + _widens * v < 0 ? -1 : 1;
            return new Uv(Math.Atan2(side * local.Y, side * local.X), v);
        }
    }

    /// <summary>A curve turned about an axis. U is the angle from where the curve is, V its parameter.</summary>
    private sealed class Revolved : SurfaceForm
    {
        private readonly Vec _origin, _axis;
        private readonly CurveForm _profile;
        private readonly double _round;
        private readonly (double T, double Radius, double Height)[] _seeds;

        private Revolved(Vec origin, Vec axis, CurveForm profile)
        {
            (_origin, _axis, _profile) = (origin, axis, profile);
            // A whole circle can be recorded with ends or without.
            _round = profile.At(profile.Start).DistanceTo(profile.At(profile.End)) < Tiny ? profile.End - profile.Start : 0;
            (Low, High, Period) = (new Uv(0, profile.Start), new Uv(Math.Tau, profile.End), new Uv(Math.Tau, _round));
            const int Parts = 64;
            _seeds = Enumerable.Range(0, Parts + 1).Select(i => profile.Start + (profile.End - profile.Start) * i / Parts).Select(t => (t, Polar(t).Radius, Polar(t).Height)).ToArray();
            Poles = Enumerable.Range(0, _seeds.Length).Where(i => (i == 0 || _seeds[i - 1].Radius >= _seeds[i].Radius) && (i == Parts || _seeds[i + 1].Radius > _seeds[i].Radius))
                .Select(i => Least(i, t => Polar(t).Radius)).Where(t => Polar(t).Radius < 1e-6).ToList();
        }

        public static Revolved Of(Recorded surface)
        {
            var frame = Frame.Of(surface);
            if (surface.Child("GetProfileCurveInWorldCoordinates") is { } world) return new Revolved(frame.Origin, frame.Axis, CurveForm.Of(world));
            var own = surface.Child("GetProfileCurve") ?? throw surface.Missing("GetProfileCurveInWorldCoordinates");
            return new Revolved(frame.Origin, frame.Axis, new Placed(CurveForm.Of(own), frame));
        }

        public override Vec At(Uv at) => _origin + (_profile.At(_round > 0 ? at.V - Math.Floor((at.V - _profile.Start) / _round) * _round : at.V) - _origin).Turned(_axis, at.U);

        public override Uv Locate(Vec point, Uv? near)
        {
            var from = point - _origin;
            var height = from.Dot(_axis);
            var radius = (from - _axis * height).Length;
            double Miss(double r, double h) => (r - radius) * (r - radius) + (h - height) * (h - height);
            var best = Enumerable.Range(0, _seeds.Length).MinBy(i => Miss(_seeds[i].Radius, _seeds[i].Height));
            var v = Least(best, t => Polar(t) is var (r, h) ? Miss(r, h) : 0);
            var on = _profile.At(v) - _origin;
            on -= _axis * on.Dot(_axis);
            if (on.Length < 1e-6 || radius < 1e-6) return new Uv(near?.U ?? 0, v);
            var other = from - _axis * height;
            return new Uv(Math.Atan2(on.Cross(other).Dot(_axis), on.Dot(other)), v);
        }

        private (double Radius, double Height) Polar(double t)
        {
            var from = _profile.At(t) - _origin;
            var height = from.Dot(_axis);
            return ((from - _axis * height).Length, height);
        }

        /// <summary>The parameter with the least value around a seed, by golden section.</summary>
        private double Least(int seed, Func<double, double> value)
        {
            double a = _seeds[Math.Max(seed - 1, 0)].T, b = _seeds[Math.Min(seed + 1, _seeds.Length - 1)].T;
            var (ends, golden) = ((a, b), (Math.Sqrt(5) - 1) / 2);
            for (var i = 0; i < 60; i++)
            {
                double c = b - golden * (b - a), d = a + golden * (b - a);
                if (value(c) <= value(d)) b = d;
                else a = c;
            }

            // The section only comes near the end of a range, and a pole is often exactly there.
            return new[] { (a + b) / 2, ends.a, ends.b }.MinBy(value);
        }

        private sealed class Placed : CurveForm
        {
            private readonly CurveForm _of;
            private readonly Frame _frame;

            public Placed(CurveForm of, Frame frame) => (_of, _frame, Start, End) = (of, frame, of.Start, of.End);

            public override Vec At(double t) => _frame.Out(_of.At(t));
        }
    }

    /// <summary>A surface with ends, whose points are found by search.</summary>
    private abstract class Searched : SurfaceForm
    {
        private (Uv At, Vec Point)[]? _seeds;

        protected abstract (IReadOnlyList<double> U, IReadOnlyList<double> V) Grid();

        public override Uv Locate(Vec point, Uv? near)
        {
            if (near is { } hint && Walk(point, hint) is var close && At(close).DistanceTo(point) < Tiny) return close;
            if (_seeds is null)
            {
                var (us, vs) = Grid();
                _seeds = us.SelectMany(u => vs.Select(v => new Uv(u, v))).Select(at => (at, At(at))).ToArray();
            }

            var best = _seeds.OrderBy(s => s.Point.DistanceTo(point)).Take(4).Select(s => Walk(point, s.At)).ToList();
            return best.MinBy(at => At(at).DistanceTo(point));
        }

        /// <summary>Newton's method, kept inside the surface.</summary>
        private Uv Walk(Vec point, Uv at)
        {
            var miss = At(at).DistanceTo(point);
            for (var i = 0; i < 30 && miss > Tiny / 100; i++)
            {
                var (u, v) = Slopes(at);
                var to = point - At(at);
                double uu = u.Dot(u), uv = u.Dot(v), vv = v.Dot(v), a = to.Dot(u), b = to.Dot(v);
                var size = uu * vv - uv * uv;
                var step = size > 1e-14 * uu * vv ? new Uv((a * vv - b * uv) / size, (b * uu - a * uv) / size) : vv > 0 ? new Uv(0, b / vv) : new Uv(uu > 0 ? a / uu : 0, 0);
                var moved = false;
                for (var part = 1.0; part > 1e-3 && !moved; part /= 2)
                {
                    var next = Inside(at + step * part);
                    if (At(next).DistanceTo(point) is var left && left < miss) (at, miss, moved) = (next, left, true);
                }

                if (!moved) break;
            }

            return at;
        }

        private Uv Inside(Uv at) => new(Inside(at.U, Low.U, High.U, Period.U), Inside(at.V, Low.V, High.V, Period.V));

        private static double Inside(double value, double low, double high, double period) =>
            period > 0 ? value - Math.Floor((value - low) / period) * period : Math.Clamp(value, low, high);
    }

    /// <summary>Straight lines from one curve, or point, to another. V goes from the first to the second.</summary>
    private sealed class Ruled : Searched
    {
        private readonly CurveForm? _first, _second;
        private readonly Vec _from, _to;
        private readonly bool _turned;

        /// <param name="beyond">Whether the surface goes on past its curves.</param>
        private Ruled(CurveForm? first, Vec from, CurveForm? second, Vec to, bool turned, bool beyond = false)
        {
            (_first, _from, _second, _to, _turned) = (first, from, second, to, turned);
            (Low, High) = (new Uv(0, 0), new Uv(1, 1));
            Period = new Uv(At(new Uv(0, 0)).DistanceTo(At(new Uv(1, 0))) < Tiny && At(new Uv(0, 1)).DistanceTo(At(new Uv(1, 1))) < Tiny ? 1 : 0, 0);
            Poles = first is null ? [0] : second is null ? [1] : [];
            if (!beyond) return;
            var wider = Period.U == 0 && first is null or { GoesOn: true } && second is null or { GoesOn: true };
            (Low, High) = (new Uv(wider ? -1 : 0, -4), new Uv(wider ? 2 : 1, 5));
        }

        public static IEnumerable<SurfaceForm> Of(Recorded surface)
        {
            var (first, second) = (Curve("GetFirstProfileCurve"), Curve("GetSecondProfileCurve"));
            if (first is null && second is null) throw surface.Missing("profile curve");
            var from = first is null ? surface.NeedPoint("GetFirstProfilePoint") : Vec.Zero;
            var to = second is null ? surface.NeedPoint("GetSecondProfilePoint") : Vec.Zero;
            yield return new Ruled(first, from, second, to, false);
            if (first is not null && second is not null) yield return new Ruled(first, from, second, to, true);
            yield return new Ruled(first, from, second, to, false, beyond: true);
            if (first is not null && second is not null) yield return new Ruled(first, from, second, to, true, beyond: true);

            CurveForm? Curve(string name) => surface.Child(name) is { } curve ? CurveForm.Of(curve) : null;
        }

        public override Vec At(Uv at) => On(_first, _from, at.U) * (1 - at.V) + On(_second, _to, _turned ? 1 - at.U : at.U) * at.V;

        private static Vec On(CurveForm? curve, Vec point, double u) => curve?.At(curve.Start + (curve.End - curve.Start) * u) ?? point;

        protected override (IReadOnlyList<double>, IReadOnlyList<double>) Grid() =>
            (Enumerable.Range(0, 33).Select(i => Low.U + (High.U - Low.U) * i / 32).ToList(), Enumerable.Range(0, 5).Select(i => Low.V + (High.V - Low.V) * i / 4).ToList());
    }

    /// <summary>A NURBS surface, which stands for any that Revit gives no simpler form of.</summary>
    private sealed class Patch : Searched
    {
        private readonly Spline _u, _v;
        private readonly Vec[] _points;
        private readonly double[]? _weights;
        private readonly bool _uFirst;

        private Patch(Spline u, Spline v, Vec[] points, double[]? weights, bool uFirst, int countU, int countV)
        {
            (_u, _v, _points, _weights, _uFirst) = (u, v, points, weights?.Length == points.Length ? weights : null, uFirst);
            (_countU, _countV) = (countU, countV);
            (Low, High) = (new Uv(u.Start, v.Start), new Uv(u.End, v.End));
            bool Same(Func<double, Uv> a, Func<double, Uv> b) => Enumerable.Range(0, 9).All(i => At(a(i / 8.0)).DistanceTo(At(b(i / 8.0))) < Tiny);
            double U(double s) => u.Start + (u.End - u.Start) * s;
            double V(double s) => v.Start + (v.End - v.Start) * s;
            Period = new Uv(Same(s => new(u.Start, V(s)), s => new(u.End, V(s))) ? u.End - u.Start : 0, Same(s => new(U(s), v.Start), s => new(U(s), v.End)) ? v.End - v.Start : 0);
            Poles = new[] { v.Start, v.End }.Where(end => Same(s => new(u.Start, end), s => new(U(s), end))).ToList();
        }

        private readonly int _countU, _countV;

        /// <summary>The capture does not say which way the control points are listed, so both are tried.</summary>
        public static IEnumerable<SurfaceForm> Of(Recorded data)
        {
            var (degreeU, degreeV) = ((int)data.NeedNumber("DegreeU"), (int)data.NeedNumber("DegreeV"));
            var (knotsU, knotsV) = (data.Numbers("GetKnotsU") ?? throw data.Missing("GetKnotsU"), data.Numbers("GetKnotsV") ?? throw data.Missing("GetKnotsV"));
            var points = data.Points("GetControlPoints") ?? throw data.Missing("GetControlPoints");
            var (countU, countV) = (knotsU.Length - degreeU - 1, knotsV.Length - degreeV - 1);
            if ((long)countU * countV != points.Length) throw new NotDrawnException("The capture has a NURBS surface whose members do not fit together.");
            var (u, v) = (new Spline(degreeU, knotsU, countU), new Spline(degreeV, knotsV, countV));
            var weights = data.Numbers("GetWeights");
            yield return new Patch(u, v, points, weights, true, countU, countV);
            yield return new Patch(u, v, points, weights, false, countU, countV);
        }

        public override Vec At(Uv at)
        {
            Span<double> us = stackalloc double[_u.Degree + 1], vs = stackalloc double[_v.Degree + 1];
            var (firstU, firstV) = (_u.Basis(Wrap(at.U, Low.U, Period.U), us), _v.Basis(Wrap(at.V, Low.V, Period.V), vs));
            var (sum, total) = (Vec.Zero, 0.0);
            for (var i = 0; i < us.Length; i++)
            {
                for (var j = 0; j < vs.Length; j++)
                {
                    var index = _uFirst ? (firstU + i) * _countV + firstV + j : (firstV + j) * _countU + firstU + i;
                    var w = us[i] * vs[j] * (_weights?[index] ?? 1);
                    sum += _points[index] * w;
                    total += w;
                }
            }

            return sum * (1 / total);
        }

        /// <summary>Leaves the end where it is, so that the last point is the last and not the first.</summary>
        private static double Wrap(double value, double low, double period) =>
            period > 0 && (value < low || value > low + period) ? value - Math.Floor((value - low) / period) * period : value;

        protected override (IReadOnlyList<double>, IReadOnlyList<double>) Grid() => (_u.Seeds(_u.Start, _u.End).ToList(), _v.Seeds(_v.Start, _v.End).ToList());
    }
}
