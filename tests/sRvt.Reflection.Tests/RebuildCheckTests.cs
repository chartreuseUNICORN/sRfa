using System.Collections.Generic;
using sRvt.Geometry;

namespace sRvt.Reflection.Tests;

public class RebuildCheckTests
{
    private static RebuildCheck Check(double volume, double area, string kind = BRepKinds.Solid) => new(kind, volume, area, 100, 10, 1e-6);

    [Theory]
    [InlineData(100.00009, 10.000009, true)]
    [InlineData(100.00011, 10, false)]
    [InlineData(100, 9.99998, false)]
    [InlineData(double.NaN, 10, false)]
    public void Size_is_compared_relative_to_the_original(double volume, double area, bool same) =>
        Check(volume, area).SameSize.Should().Be(same);

    [Fact]
    public void The_volume_of_an_open_shell_is_not_compared()
    {
        Check(5, 10, BRepKinds.OpenShell).SameSize.Should().BeTrue();
        Check(5, 11, BRepKinds.OpenShell).SameSize.Should().BeFalse();
    }

    [Fact]
    public void A_solid_of_another_size_in_the_same_place_keeps_its_exact_form_and_says_so()
    {
        RebuildCheck.IsClose(1e-5).Should().BeTrue();
        Check(100.02, 10.001).Describe(3e-15).Should().Be(
            "A solid rebuilds with another size: its volume is off by 2.0E-004 and its area by 1.0E-004, relative. "
            + "No sampled point is more than 3.0E-015 ft from the original, so its exact form is used.");
    }

    [Fact]
    public void A_solid_in_another_place_is_replaced_by_its_triangles_and_says_so()
    {
        RebuildCheck.IsClose(1.1e-5).Should().BeFalse();
        Check(100.02, 10.001).Describe(1.2e-3).Should().Be(
            "A solid does not rebuild exactly: its volume is off by 2.0E-004 and its area by 1.0E-004, relative, "
            + "and a sampled point is 1.2E-003 ft from the original. Its triangles are used instead.");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_distance_that_cannot_be_measured_is_not_close(double distance)
    {
        RebuildCheck.IsClose(distance).Should().BeFalse();
        Check(100.02, 10).Describe(distance).Should().Contain("could not be measured").And.EndWith("Its triangles are used instead.");
    }

    private sealed record Built(double Volume, double Distance);

    private static readonly List<int> Own = new() { 1, 0 };

    /// <param name="stored">What the stored order gives; null when it does not build.</param>
    /// <param name="own">What the solid's own order gives.</param>
    private static RebuildChoice Choose(Built? stored, Built? own) =>
        RebuildChoice.Make(new[] { null, Own },
            order => order is null ? (stored, "stored fails.") : (own, "own fails."), built => Check(built.Volume, 10), built => built.Distance);

    [Fact]
    public void The_own_order_is_tried_when_the_stored_one_does_not_build()
    {
        var choice = Choose(null, new Built(100, 0));

        choice.Order.Should().BeSameAs(Own);
        choice.UseTriangles.Should().BeFalse();
        choice.SizeDiffers.Should().BeFalse();
        choice.Problem.Should().BeNull();
    }

    [Fact]
    public void An_order_with_the_originals_size_is_preferred_to_one_that_is_only_close()
    {
        Choose(new Built(100, 0), new Built(100, 0)).Order.Should().BeNull();

        var choice = Choose(new Built(101, 0), new Built(100, 0));
        choice.Order.Should().BeSameAs(Own);
        choice.Problem.Should().BeNull();
    }

    [Fact]
    public void Without_the_originals_size_the_first_close_order_is_used_and_reported()
    {
        Choose(new Built(101, 0), new Built(101, 0)).Order.Should().BeNull();

        var choice = Choose(new Built(101, 1), new Built(101, 0));
        choice.Order.Should().BeSameAs(Own);
        choice.UseTriangles.Should().BeFalse();
        choice.SizeDiffers.Should().BeTrue();
        choice.Problem.Should().EndWith("so its exact form is used.");
    }

    /// <summary>The distance between a solid and its inverse is nothing, so only the sign tells them apart.</summary>
    [Fact]
    public void A_solid_that_comes_out_inside_out_is_replaced_by_its_triangles_and_says_so()
    {
        var choice = Choose(new Built(-100, 0), null);
        choice.UseTriangles.Should().BeTrue();
        choice.Problem.Should().Be("A solid does not rebuild exactly: it comes out inside out. Its triangles are used instead.");

        Choose(new Built(-100, 0), new Built(101, 0)).Order.Should().BeSameAs(Own, "another order may still give the shape");
    }

    [Theory]
    [InlineData(BRepKinds.Solid, null, -2, true)]
    [InlineData(BRepKinds.Solid, null, 2, false)]
    [InlineData(BRepKinds.Solid, true, -2, false)]
    [InlineData(BRepKinds.Solid, true, 2, true)]
    [InlineData(BRepKinds.Solid, null, 0, false)]
    [InlineData(BRepKinds.OpenShell, null, -2, false)]
    public void Only_a_recorded_void_may_have_a_negative_volume(string kind, bool? isVoid, double volume, bool insideOut) =>
        RebuildCheck.IsInsideOut(new BRepDef { Kind = kind, IsVoid = isVoid }, volume).Should().Be(insideOut);

    [Fact]
    public void Triangles_are_used_when_no_order_gives_the_shape()
    {
        var apart = Choose(new Built(101, 1), new Built(101, double.PositiveInfinity));
        apart.Order.Should().BeNull();
        apart.UseTriangles.Should().BeTrue();
        apart.Problem.Should().Contain("1.0E+000 ft");

        var failed = Choose(null, null);
        failed.UseTriangles.Should().BeTrue();
        failed.SizeDiffers.Should().BeFalse();
        failed.Problem.Should().Be("A solid does not rebuild exactly: stored fails.");
    }
}
