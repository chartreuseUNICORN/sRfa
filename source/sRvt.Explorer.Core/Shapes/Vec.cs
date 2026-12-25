namespace sRvt.Explorer.Shapes;

/// <summary>A point or direction in feet, in double precision: a model can lie miles from its origin.</summary>
internal readonly record struct Vec(double X, double Y, double Z)
{
    public static readonly Vec Zero = new(0, 0, 0);

    public double Length => Math.Sqrt(Dot(this));

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public static Vec operator +(Vec a, Vec b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vec operator *(Vec a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    public double Dot(Vec b) => X * b.X + Y * b.Y + Z * b.Z;

    public Vec Cross(Vec b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);

    public double DistanceTo(Vec b) => (this - b).Length;

    /// <summary>The same direction with length 1; zero stays zero.</summary>
    public Vec Unit() => Length is > 1e-300 and var length ? this * (1 / length) : Zero;

    /// <summary>Some unit vector at a right angle to this one.</summary>
    public Vec Perpendicular() => Cross(Math.Abs(X) < 0.6 * Length ? new Vec(1, 0, 0) : new Vec(0, 1, 0)).Unit();

    /// <summary>In radians, from 0 to pi. 0 when either has no direction.</summary>
    public double AngleTo(Vec b) => Length == 0 || b.Length == 0 ? 0 : Math.Atan2(Cross(b).Length, Dot(b));

    /// <summary>This, turned about an axis of length 1 through the origin.</summary>
    public Vec Turned(Vec axis, double angle)
    {
        var (sin, cos) = Math.SinCos(angle);
        return this * cos + axis.Cross(this) * sin + axis * (axis.Dot(this) * (1 - cos));
    }
}

/// <summary>A place on a surface, in its own two parameters.</summary>
internal readonly record struct Uv(double U, double V)
{
    public static Uv operator +(Uv a, Uv b) => new(a.U + b.U, a.V + b.V);

    public static Uv operator -(Uv a, Uv b) => new(a.U - b.U, a.V - b.V);

    public static Uv operator *(Uv a, double s) => new(a.U * s, a.V * s);

    public double Cross(Uv b) => U * b.V - V * b.U;

    public double Dot(Uv b) => U * b.U + V * b.V;
}
