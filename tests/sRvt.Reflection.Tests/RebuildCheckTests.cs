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
            + "It is at most 3.0E-015 ft from the original, so its exact form is used.");
    }

    [Fact]
    public void A_solid_in_another_place_is_replaced_by_its_triangles_and_says_so()
    {
        RebuildCheck.IsClose(1.1e-5).Should().BeFalse();
        Check(100.02, 10.001).Describe(1.2e-3).Should().Be(
            "A solid does not rebuild exactly: its volume is off by 2.0E-004 and its area by 1.0E-004, relative, "
            + "and it is up to 1.2E-003 ft from the original. Its triangles are used instead.");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_distance_that_cannot_be_measured_is_not_close(double distance)
    {
        RebuildCheck.IsClose(distance).Should().BeFalse();
        Check(100.02, 10).Describe(distance).Should().Contain("could not be measured").And.EndWith("Its triangles are used instead.");
    }
}
