// Revit-free: compiled into tests/sRvt.Reflection.Tests as well.
using System;
using System.Collections.Generic;

namespace sRvt.Geometry;

/// <summary>
/// A recorded ruled surface from a point to a curve, as the one from the curve to the point: the
/// only way round a factory takes them.
/// </summary>
/// <remarks>
/// The points are the same and the rulings run the other way. That turns the parametric normal
/// around, so the same orientation is recorded by the opposite flag.
/// </remarks>
internal static class RuledConversion
{
    /// <summary>Returns null when the first profile is not a point.</summary>
    /// <param name="surface">Members named <c>...First...</c> and <c>...Second...</c>, one pair for each kind of profile.</param>
    /// <param name="orientationMember">The flag that compares the surface's normal with its parametric one.</param>
    public static ValueNode? CurveFirst(ValueNode surface, string orientationMember)
    {
        if (!surface.Members!.TryGetValue("GetFirstProfilePoint", out var point) || point.Kind != ValueKinds.Object)
            return null;

        var swapped = new Dictionary<string, ValueNode>(StringComparer.Ordinal);
        foreach (var member in surface.Members)
        {
            var name = member.Key.Contains("First") ? member.Key.Replace("First", "Second") : member.Key.Replace("Second", "First");
            swapped[name] = member.Value;
        }

        if (swapped.TryGetValue(orientationMember, out var matches) && matches.AsBool is { } flag)
            swapped[orientationMember] = ValueNode.FromBool(!flag);
        return ValueNode.FromObject(surface.TypeName!, swapped);
    }
}
