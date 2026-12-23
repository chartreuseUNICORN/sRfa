namespace sRvt.Explorer.Shapes;

/// <summary>How closely triangles and segments follow the exact shape.</summary>
/// <param name="Distance">In feet: how far the middle of a segment may be from the curve.</param>
internal sealed record Fineness(double Distance)
{
    /// <summary>In radians: how much a curve may turn from one half of a segment to the other. Gives a circle 32 sides.</summary>
    public double Turn { get; init; } = 0.15;

    /// <summary>The smallest distance that makes a difference to see.</summary>
    public const double Least = 1e-5;

    /// <summary>With as many times more segments: the distance goes with the square of the turn.</summary>
    public Fineness Closer(int times) => new(Distance / (times * times)) { Turn = Turn / times };
}

/// <summary>A curve as a function of one parameter.</summary>
internal abstract class CurveForm
{
    public double Start { get; protected init; }

    public double End { get; protected init; } = 1;

    public abstract Vec At(double t);

    /// <summary>Whether it goes on past its ends in the way it runs between them.</summary>
    public virtual bool GoesOn => false;

    /// <summary>Parameters from start to end, with at least one between any two bends.</summary>
    protected virtual IEnumerable<double> Seeds() => Even(Start, End, 4);

    /// <summary>Points along the curve, from its start to its end.</summary>
    public virtual List<Vec> Sample(Fineness fineness)
    {
        var points = new List<Vec>();
        var (last, from) = (Vec.Zero, double.NaN);
        foreach (var t in Seeds())
        {
            var point = At(t);
            if (points.Count > 0) Split(from, last, t, point, 0);
            points.Add(point);
            (from, last) = (t, point);
        }

        return points;

        void Split(double a, Vec first, double b, Vec second, int depth)
        {
            var middle = (a + b) / 2;
            var point = At(middle);
            if (depth >= 10 || (point.DistanceTo((first + second) * 0.5) <= fineness.Distance && (point - first).AngleTo(second - point) <= fineness.Turn))
                return;
            Split(a, first, middle, point, depth + 1);
            points.Add(point);
            Split(middle, point, b, second, depth + 1);
        }
    }

    protected static IEnumerable<double> Even(double from, double to, int parts) => Enumerable.Range(0, parts + 1).Select(i => from + (to - from) * i / parts);

    /// <summary>Throws <see cref="NotDrawnException"/> for a type that is not known here, or one with members missing.</summary>
    public static CurveForm Of(Recorded curve)
    {
        var ends = curve.NumberEnds("GetEndParameter");
        switch (curve.Type)
        {
            case "Line":
                if (curve.Ends("GetEndPoint") is { } line) return new Segment(line.Start, line.End);
                return new Endless(curve.NeedPoint("Origin"), curve.NeedPoint("Direction"));
            case "Arc":
                var radius = curve.NeedNumber("Radius");
                return new Ellipse(curve.NeedPoint("Center"), curve.NeedPoint("XDirection") * radius, curve.NeedPoint("YDirection") * radius, ends);
            case "Ellipse":
                return new Ellipse(curve.NeedPoint("Center"), curve.NeedPoint("XDirection") * curve.NeedNumber("RadiusX"),
                    curve.NeedPoint("YDirection") * curve.NeedNumber("RadiusY"), ends);
            case "CylindricalHelix":
                return new Helix(curve.NeedPoint("BasePoint"), curve.NeedPoint("XVector"), curve.NeedPoint("ZVector"), curve.NeedNumber("Radius"),
                    curve.NeedNumber("Pitch"), ends ?? throw curve.Missing("GetEndParameter"));
            case "NurbSpline":
                var control = curve.Points("CtrlPoints") ?? throw curve.Missing("CtrlPoints");
                return new Nurbs((int)curve.NeedNumber("Degree"), curve.Numbers("Knots") ?? throw curve.Missing("Knots"), control, curve.Numbers("Weights"), ends);
            case "HermiteSpline":
                return new Hermite(curve.Points("ControlPoints") ?? throw curve.Missing("ControlPoints"), curve.Points("Tangents") ?? throw curve.Missing("Tangents"),
                    curve.Numbers("Parameters") ?? throw curve.Missing("Parameters"));
        }

        if ((curve.Points("Tessellate") ?? curve.Points("GetCoordinates")) is { Length: > 1 } points) return new Polyline(points);
        throw new NotDrawnException($"The preview cannot draw a {curve.Type} yet.");
    }

    private sealed class Segment(Vec start, Vec end) : CurveForm
    {
        public override Vec At(double t) => start + (end - start) * t;

        public override bool GoesOn => true;

        public override List<Vec> Sample(Fineness fineness) => [start, end];
    }

    /// <summary>A line without ends, as the profile of a surface can be. A thousand feet each way stands for it.</summary>
    private sealed class Endless : CurveForm
    {
        private readonly Vec _origin, _direction;

        public Endless(Vec origin, Vec direction) => (_origin, _direction, Start, End) = (origin, direction.Unit(), -1000, 1000);

        public override Vec At(double t) => _origin + _direction * t;
    }

    private sealed class Polyline(Vec[] points) : CurveForm
    {
        public override Vec At(double t)
        {
            var at = Math.Clamp(t, 0, 1) * (points.Length - 1);
            var i = Math.Min((int)at, points.Length - 2);
            return points[i] + (points[i + 1] - points[i]) * (at - i);
        }

        public override List<Vec> Sample(Fineness fineness) => [.. points];
    }

    /// <summary>A circle or ellipse, or a part of one.</summary>
    private sealed class Ellipse : CurveForm
    {
        private readonly Vec _center, _x, _y;

        public Ellipse(Vec center, Vec x, Vec y, (double Start, double End)? ends)
        {
            (_center, _x, _y) = (center, x, y);
            (Start, End) = ends ?? (0, Math.Tau);
        }

        public override Vec At(double t)
        {
            var (sin, cos) = Math.SinCos(t);
            return _center + _x * cos + _y * sin;
        }

        public override bool GoesOn => true;

        protected override IEnumerable<double> Seeds() => Even(Start, End, Math.Max(1, (int)Math.Ceiling(Math.Abs(End - Start) / 1.6)));
    }

    private sealed class Helix : CurveForm
    {
        private readonly Vec _base, _x, _y, _z;
        private readonly double _pitch;

        public Helix(Vec center, Vec x, Vec z, double radius, double pitch, (double Start, double End) ends) =>
            (_base, _x, _y, _z, _pitch, Start, End) = (center, x.Unit() * radius, z.Unit().Cross(x.Unit()) * radius, z.Unit(), pitch, ends.Start, ends.End);

        public override Vec At(double t)
        {
            var (sin, cos) = Math.SinCos(t);
            return _base + _x * cos + _y * sin + _z * (_pitch * t / Math.Tau);
        }

        protected override IEnumerable<double> Seeds() => Even(Start, End, Math.Clamp((int)Math.Ceiling(Math.Abs(End - Start) / 1.6), 1, 10_000));
    }

    private sealed class Nurbs : CurveForm
    {
        private readonly Spline _spline;
        private readonly Vec[] _points;
        private readonly double[]? _weights;

        public Nurbs(int degree, double[] knots, Vec[] points, double[]? weights, (double Start, double End)? ends)
        {
            _spline = new Spline(degree, knots, points.Length);
            (_points, _weights) = (points, weights?.Length == points.Length ? weights : null);
            (Start, End) = ends ?? (_spline.Start, _spline.End);
        }

        public override Vec At(double t)
        {
            Span<double> basis = stackalloc double[_spline.Degree + 1];
            var first = _spline.Basis(t, basis);
            var (sum, total) = (Vec.Zero, 0.0);
            for (var i = 0; i < basis.Length; i++)
            {
                var w = basis[i] * (_weights?[first + i] ?? 1);
                sum += _points[first + i] * w;
                total += w;
            }

            return sum * (1 / total);
        }

        protected override IEnumerable<double> Seeds() => _spline.Seeds(Start, End);
    }

    private sealed class Hermite : CurveForm
    {
        private readonly Vec[] _points, _tangents;
        private readonly double[] _at;

        public Hermite(Vec[] points, Vec[] tangents, double[] parameters)
        {
            if (points.Length < 2 || tangents.Length != points.Length || parameters.Length != points.Length || Enumerable.Range(1, points.Length - 1).Any(i => !(parameters[i] > parameters[i - 1])))
                throw new NotDrawnException("The capture has a HermiteSpline whose members do not fit together.");
            (_points, _tangents, _at, Start, End) = (points, tangents, parameters, parameters[0], parameters[^1]);
        }

        public override Vec At(double t)
        {
            var i = 0;
            while (i < _at.Length - 2 && t >= _at[i + 1]) i++;
            var h = _at[i + 1] - _at[i];
            var s = (t - _at[i]) / h;
            var r = 1 - s;
            return _points[i] * ((1 + 2 * s) * r * r) + _tangents[i] * (h * s * r * r) + _points[i + 1] * (s * s * (3 - 2 * s)) - _tangents[i + 1] * (h * s * s * r);
        }

        protected override IEnumerable<double> Seeds() => Enumerable.Range(0, _at.Length - 1).SelectMany(i => new[] { _at[i], (_at[i] + _at[i + 1]) / 2 }).Append(_at[^1]);
    }
}

/// <summary>The knots of a B-spline in one direction.</summary>
internal sealed class Spline
{
    private readonly double[] _knots;
    private readonly int _count;

    public Spline(int degree, double[] knots, int count)
    {
        if (degree is < 1 or > 25 || count <= degree || knots.Length != count + degree + 1 || Enumerable.Range(1, knots.Length - 1).Any(i => !(knots[i] >= knots[i - 1]))
            || !(knots[count] > knots[degree]))
            throw new NotDrawnException("The capture has a spline whose members do not fit together.");
        (Degree, _knots, _count) = (degree, knots, count);
    }

    public int Degree { get; }

    public double Start => _knots[Degree];

    public double End => _knots[_count];

    /// <summary>The weights of the <see cref="Degree"/> + 1 control points that act at a parameter. Returns the first of them.</summary>
    public int Basis(double t, Span<double> basis)
    {
        t = Math.Clamp(t, Start, End);
        int low = Degree, high = _count;
        while (high - low > 1)
        {
            var middle = (low + high) / 2;
            if (t >= _knots[middle]) low = middle;
            else high = middle;
        }

        // At the end, the last span that is not empty.
        while (_knots[low + 1] <= _knots[low]) low--;
        basis[0] = 1;
        for (var d = 1; d <= Degree; d++)
        {
            var carried = 0.0;
            for (var i = 0; i < d; i++)
            {
                double right = _knots[low + i + 1], left = _knots[low + i + 1 - d];
                var part = basis[i] / (right - left);
                basis[i] = carried + (right - t) * part;
                carried = (t - left) * part;
            }

            basis[d] = carried;
        }

        return low - Degree;
    }

    /// <summary>Every knot between two parameters, and points between them.</summary>
    public IEnumerable<double> Seeds(double from, double to)
    {
        var stops = _knots.Where(k => k > from && k < to).Prepend(from).Append(to).Distinct().ToList();
        var parts = Math.Max(Degree, 2);
        for (var i = 1; i < stops.Count; i++)
        {
            for (var j = 0; j < parts; j++) yield return stops[i - 1] + (stops[i] - stops[i - 1]) * j / parts;
        }

        yield return to;
    }
}
