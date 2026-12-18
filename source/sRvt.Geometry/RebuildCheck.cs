// Revit-free: compiled into tests/sRvt.Reflection.Tests as well.
using System;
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
    }

    /// <summary>Relative.</summary>
    public double VolumeError { get; }

    /// <summary>Relative.</summary>
    public double AreaError { get; }

    /// <summary>Not a number counts as different.</summary>
    public bool SameSize => VolumeError <= _tolerance && AreaError <= _tolerance;

    /// <summary>Whether a solid of another size is still the same shape. A distance that could not be measured is not.</summary>
    public static bool IsClose(double distance) => distance <= MaxDistance;

    /// <summary>What to say of a solid that builds but has another size.</summary>
    /// <param name="distance">Between the two, in feet.</param>
    public string Describe(double distance)
    {
        var size = string.Format(CultureInfo.InvariantCulture,
            "its volume is off by {0:E1} and its area by {1:E1}, relative", VolumeError, AreaError);
        if (double.IsNaN(distance) || double.IsInfinity(distance))
            return $"A solid does not rebuild exactly: {size}, and its distance from the original could not be measured. Its triangles are used instead.";

        var apart = distance.ToString("E1", CultureInfo.InvariantCulture);
        return IsClose(distance)
            ? $"A solid rebuilds with another size: {size}. It is at most {apart} ft from the original, so its exact form is used."
            : $"A solid does not rebuild exactly: {size}, and it is up to {apart} ft from the original. Its triangles are used instead.";
    }

    private static double Relative(double actual, double expected) =>
        Math.Abs(actual - expected) / Math.Max(Math.Abs(expected), 1e-12);
}
