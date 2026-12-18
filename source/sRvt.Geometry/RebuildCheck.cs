// Revit-free: compiled into tests/sRvt.Reflection.Tests as well.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace sRvt.Geometry;

/// <summary>
/// How a solid rebuilt from its record compares with its original, and whether the exact form is
/// used because of it or triangles are recorded instead.
/// </summary>
/// <remarks>
/// Size alone does not decide. Revit approximates the volume and area of solids with curved edges,
/// so equal solids can differ in them. Where the size differs, the distance between the two decides.
/// </remarks>
internal sealed class RebuildCheck
{
    /// <summary>
    /// The furthest, in feet, that the exact form may be from its original: 3 micrometres. Far above
    /// the noise of measuring equal solids, and far below Revit's own vertex tolerance (about 5e-4 ft),
    /// within which it takes two points for one.
    /// </summary>
    public const double MaxDistance = 1e-5;

    private readonly double _tolerance;

    /// <param name="kind">One of <see cref="BRepKinds"/>. An open shell encloses nothing, so its volume is not compared.</param>
    /// <param name="volume">The rebuilt solid's.</param>
    /// <param name="area">The rebuilt solid's.</param>
    /// <param name="originalVolume">The original's volume.</param>
    /// <param name="originalArea">The original's area.</param>
    /// <param name="tolerance">Largest relative difference that still counts as the same size.</param>
    public RebuildCheck(string? kind, double volume, double area, double originalVolume, double originalArea, double tolerance)
    {
        _tolerance = tolerance;
        VolumeError = kind == BRepKinds.Solid ? Relative(volume, originalVolume) : 0;
        AreaError = Relative(area, originalArea);
        InsideOut = kind == BRepKinds.Solid && (originalVolume < 0 ? volume > 0 : originalVolume > 0 && volume < 0);
    }

    /// <summary>Whether a rebuilt volume has the sign that its record does not: negative unless it is a void.</summary>
    public static bool IsInsideOut(BRepDef recorded, double volume) =>
        recorded.Kind == BRepKinds.Solid && (recorded.IsVoid == true ? volume > 0 : volume < 0);

    /// <summary>
    /// One of the two is the other turned inside out, at least by its volume. The distance between them
    /// does not show it, because it does not depend on which side is the inside.
    /// </summary>
    public bool InsideOut { get; }

    /// <summary>Relative.</summary>
    public double VolumeError { get; }

    /// <summary>Relative.</summary>
    public double AreaError { get; }

    /// <summary>Not a number counts as different.</summary>
    public bool SameSize => VolumeError <= _tolerance && AreaError <= _tolerance;

    /// <summary>Whether a solid of another size is still the same shape. A distance that could not be measured is not.</summary>
    public static bool IsClose(double distance) => distance <= MaxDistance;

    /// <summary>What to say of a solid that builds but has another size.</summary>
    /// <param name="distance">Between the two, in feet, as <c>SolidDistance</c> samples it.</param>
    public string Describe(double distance)
    {
        if (InsideOut)
            return "A solid does not rebuild exactly: it comes out inside out. Its triangles are used instead.";

        var size = string.Format(CultureInfo.InvariantCulture,
            "its volume is off by {0:E1} and its area by {1:E1}, relative", VolumeError, AreaError);
        if (double.IsNaN(distance) || double.IsInfinity(distance))
            return $"A solid does not rebuild exactly: {size}, and its distance from the original could not be measured. Its triangles are used instead.";

        var apart = distance.ToString("E1", CultureInfo.InvariantCulture);
        return IsClose(distance)
            ? $"A solid rebuilds with another size: {size}. No sampled point is more than {apart} ft from the original, so its exact form is used."
            : $"A solid does not rebuild exactly: {size}, and a sampled point is {apart} ft from the original. Its triangles are used instead.";
    }

    private static double Relative(double actual, double expected) =>
        Math.Abs(actual - expected) / Math.Max(Math.Abs(expected), 1e-12);
}

/// <summary>Which face order a record is rebuilt in, or that triangles are used instead.</summary>
/// <remarks>
/// The same faces in another order can give another size, or not build at all. So every order is
/// tried before triangles are used: the first that gives the original's size, else the first that is
/// close to the original and not inside out.
/// </remarks>
internal sealed class RebuildChoice
{
    private RebuildChoice(List<int>? order, bool sizeDiffers, bool useTriangles, string? problem)
    {
        Order = order;
        SizeDiffers = sizeDiffers;
        UseTriangles = useTriangles;
        Problem = problem;
    }

    /// <summary>The order to use; null for the stored one.</summary>
    public List<int>? Order { get; }

    /// <summary>It builds, but in no order with the original's size.</summary>
    public bool SizeDiffers { get; }

    /// <summary>The exact form does not give the shape.</summary>
    public bool UseTriangles { get; }

    /// <summary>What to report. Null when the chosen order gives the original's size.</summary>
    public string? Problem { get; }

    /// <param name="orders">In order of preference.</param>
    /// <param name="build">Rebuilds in an order, or says why it cannot.</param>
    /// <param name="check">Compares what was built with the original.</param>
    /// <param name="distance">From what was built to the original, in feet. Only asked when no order gives the size.</param>
    public static RebuildChoice Make<T>(
        IEnumerable<List<int>?> orders, Func<List<int>?, (T? Built, string? Why)> build, Func<T, RebuildCheck> check, Func<T, double> distance)
        where T : class
    {
        string? failure = null;
        var others = new List<(List<int>? Order, T Built, RebuildCheck Check)>();
        foreach (var order in orders)
        {
            var (built, why) = build(order);
            if (built is null)
            {
                failure ??= why;
                continue;
            }

            var compared = check(built);
            if (compared.SameSize)
                return new RebuildChoice(order, false, false, null);
            others.Add((order, built, compared));
        }

        string? problem = null;
        foreach (var (order, built, compared) in others)
        {
            var apart = compared.InsideOut ? double.NaN : distance(built);
            if (RebuildCheck.IsClose(apart))
                return new RebuildChoice(order, true, false, compared.Describe(apart));
            problem ??= compared.Describe(apart);
        }

        return new RebuildChoice(null, others.Count > 0, true, problem ?? "A solid does not rebuild exactly: " + failure);
    }
}
