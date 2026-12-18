using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Geometry;

namespace sRvt.Reflection.Tests;

public class FaceMaterialsTests
{
    private readonly List<string> _problems = new();

    private IReadOnlyList<string?>? Known(params string?[] materials) =>
        FaceMaterials.Known(materials, m => m != "gone", _problems);

    [Fact]
    public void A_material_the_document_lacks_is_left_out_and_reported()
    {
        Known("a", "gone", null, "gone").Should().Equal("a", null, null, null);
        Known("gone").Should().Equal(new string?[] { null });

        _problems.Should().Equal(
            "The document does not have the materials of 2 of 4 faces; they are left without one.",
            "The document does not have the material of the faces; they are left without one.");
    }

    [Fact]
    public void Materials_the_document_has_and_faces_without_one_are_no_problem()
    {
        Known("a", null).Should().Equal("a", null);
        FaceMaterials.Known<string>(null, _ => false, _problems).Should().BeNull();

        _problems.Should().BeEmpty();
    }

    [Theory]
    [InlineData("a,a", "a", false)]
    [InlineData("a", "a", false)]
    [InlineData("a,b", null, true)]
    [InlineData(",a", null, true)]
    [InlineData(",", null, false)]
    public void Only_a_material_of_all_faces_can_be_shared_and_others_are_lost(string materials, string? shared, bool lost)
    {
        FaceMaterials.Shared(materials.Split(',').Select(m => m == "" ? null : m).ToList(), out var actual).Should().Be(shared);
        actual.Should().Be(lost);
    }

    [Fact]
    public void Nothing_asked_for_is_nothing_lost()
    {
        FaceMaterials.Shared<string>(null, out var lost).Should().BeNull();
        lost.Should().BeFalse();
    }

    /// <summary>In the plane Z = <paramref name="height"/>, for X up to <paramref name="width"/>.</summary>
    private static Face At(double height, double width = 8) => new()
    {
        OnEvaluate = at => new XYZ(at.U, at.V, height),
        OnProject = p => p.X <= width ? System.Math.Abs(p.Z - height) : null
    };

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(7)]
    public void A_face_is_found_by_position_whatever_the_order_and_the_guess(int likely)
    {
        FaceMaterials.Find(At(2), new[] { At(0), At(1), At(2) }, likely).Should().Be(2);
        FaceMaterials.Find(At(2), new[] { At(2), At(1), At(0) }, likely).Should().Be(0);
        FaceMaterials.Find(At(2 + 1e-12), new[] { At(1), At(2) }, likely).Should().Be(1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void The_face_that_most_points_are_on_is_taken_and_none_when_it_is_elsewhere(int likely)
    {
        FaceMaterials.Find(At(2), new[] { At(2, width: 2), At(2, width: 6) }, likely).Should().Be(1);
        FaceMaterials.Find(At(2), new[] { At(0), At(2.001) }, likely).Should().BeNull();
    }
}
