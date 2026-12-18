using System;

namespace sRvt;

/// <summary>What happened to a node's geometry between two captures.</summary>
public enum GeometryChange
{
    Unchanged,

    /// <summary>Same shape, different placement.</summary>
    Moved,

    /// <summary>Different shape, same placement.</summary>
    ShapeChanged,

    ShapeChangedAndMoved
}

/// <summary>Compares the geometry of one element across two captures (docs/GEOMETRY-PLAN.md, "Hashes").</summary>
public static class GeometryChanges
{
    /// <summary>
    /// Compares <see cref="NodeGeometry.Shape"/> and <see cref="NodeGeometry.PlacementHash"/>, and
    /// nothing else. A node that has geometry in only one capture was not changed but gained or
    /// lost it, so the caller decides that case first.
    /// </summary>
    public static GeometryChange Classify(NodeGeometry before, NodeGeometry after)
    {
        if (before is null) throw new ArgumentNullException(nameof(before));
        if (after is null) throw new ArgumentNullException(nameof(after));

        var sameShape = string.Equals(before.Shape, after.Shape, StringComparison.Ordinal);
        var samePlacement = string.Equals(before.PlacementHash, after.PlacementHash, StringComparison.Ordinal);

        return (sameShape, samePlacement) switch
        {
            (true, true) => GeometryChange.Unchanged,
            (true, false) => GeometryChange.Moved,
            (false, true) => GeometryChange.ShapeChanged,
            (false, false) => GeometryChange.ShapeChangedAndMoved
        };
    }
}
