using System;

namespace sRvt.Model.Tests;

/// <summary>The table in docs/GEOMETRY-PLAN.md, "Hashes".</summary>
public class GeometryChangesTests
{
    [Theory]
    [InlineData("s", "p", GeometryChange.Unchanged)]
    [InlineData("s", "q", GeometryChange.Moved)]
    [InlineData("t", "p", GeometryChange.ShapeChanged)]
    [InlineData("t", "q", GeometryChange.ShapeChangedAndMoved)]
    [InlineData(null, "p", GeometryChange.ShapeChanged)]
    [InlineData("s", null, GeometryChange.Moved)]
    public void Classifies_by_shape_and_placement(string? shape, string? placement, GeometryChange expected)
    {
        var before = new NodeGeometry { Shape = "s", PlacementHash = "p" };
        var after = new NodeGeometry { Shape = shape, PlacementHash = placement, Modified = true, Box = new BoxDef() };

        GeometryChanges.Classify(before, after).Should().Be(expected);
        GeometryChanges.Classify(after, before).Should().Be(expected);
    }

    [Fact]
    public void A_node_without_geometry_is_the_callers_case()
    {
        var act = () => GeometryChanges.Classify(new NodeGeometry(), null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
