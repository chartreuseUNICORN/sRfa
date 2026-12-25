// sRvt: not part of upstream LookupEngine.
namespace sRvt.Reflection;

/// <summary>
/// The rule for a double that Revit never set (docs/FORMAT.md, "A number too small to be one"): one that is not
/// zero and smaller in magnitude than the smallest normal double, 2.2250738585072014E-308, is recorded as 0.
/// </summary>
/// <remarks>
/// For values as they are read from Revit, and nowhere else: a number in a file is kept as it is. No length, angle
/// or count is that small. The capture says nothing about it, because Revit sometimes gives exactly 0 for the same
/// value; whoever wants to know passes a callback.
/// </remarks>
public static class UnsetDouble
{
    private const long Magnitude = 0x7FFFFFFFFFFFFFFF;
    private const long SmallestNormal = 0x0010000000000000;

    /// <summary>Whether the value is subnormal. By its bits: a thread can be set to compare a subnormal as equal to 0.</summary>
    public static bool Is(double value) => (BitConverter.DoubleToInt64Bits(value) & Magnitude) is > 0 and < SmallestNormal;

    /// <summary>+0.0 for an unset value, and any other with the bits it has.</summary>
    public static double ToZero(double value) => Is(value) ? 0.0 : value;

    /// <summary>As <see cref="ToZero(double)"/>, telling <paramref name="zeroed"/> the member when the value is replaced.</summary>
    public static double ToZero(double value, string member, Action<string>? zeroed)
    {
        if (!Is(value))
            return value;

        zeroed?.Invoke(member);
        return 0.0;
    }
}
