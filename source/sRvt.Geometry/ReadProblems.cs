// Revit-free: compiled into tests/sRvt.Reflection.Tests as well.
namespace sRvt.Geometry;

/// <summary>The parts of <see cref="ElementGeometry.Problems"/> that a check of a capture looks for.</summary>
public static class ReadProblems
{
    /// <summary>In every problem that says geometry is absent from the result, rather than approximate.</summary>
    public const string Missing = "could not be read and is missing";

    /// <summary>In the problem of a solid that neither its exact form nor triangles describe.</summary>
    public const string NoTriangles = "Nor could it be triangulated";

    /// <summary>The problem of an element that shows another document's geometry.</summary>
    public const string OthersMaterials = "The materials of geometry that is not known to belong to this document are left out.";
}
