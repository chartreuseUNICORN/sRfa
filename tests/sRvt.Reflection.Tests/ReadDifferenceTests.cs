using System.Collections.Generic;
using System.Linq;
using sRvt.Geometry;
using static sRvt.Model.Tests.GeometrySamples;

namespace sRvt.Reflection.Tests;

/// <summary>Each possible cause of an unstable read must look different.</summary>
public class ReadDifferenceTests
{
    private static ReadDifference.Read Read(double number = 1, List<int>? order = null, MeshDef? fallback = null, params string[] problems)
    {
        var cube = Cube();
        cube.BuildOrder = order;
        cube.Fallback = fallback;
        var blob = new GeometryBlob { Solids = { cube }, Primitives = { Primitive("T", ("a", V(number))) } };
        var key = GeometryHasher.Shape(blob);
        var node = new NodeGeometry { Shapes = { new PlacedShape { Shape = key, PlacementHash = "p" } } };
        return new ReadDifference.Read(node, new Dictionary<string, GeometryBlob> { [key] = blob }, problems);
    }

    [Fact]
    public void Noise_below_the_hash_keeps_the_keys_and_shows_both_values()
    {
        var text = ReadDifference.Describe(Read(), Read(1.0000000000000002));

        text.Should().Contain("shape keys same").And.Contain("by number: Unchanged").And.Contain("build orders same")
            .And.Contain("fallback meshes same").And.Contain("problems same")
            .And.Contain("1 numbers differ by at most 2.2E-016").And.Contain("1 -> 1.0000000000000002");
    }

    [Fact]
    public void Noise_across_a_rounding_boundary_and_wrong_data_both_change_the_key_but_not_alike()
    {
        ReadDifference.Describe(Read(1.0000000004), Read(1.0000000006)).Should().Contain("shape keys DIFFER").And.Contain("by number: Unchanged");
        ReadDifference.Describe(Read(), Read(2)).Should().Contain("shape keys DIFFER").And.Contain("by number: ShapeChanged")
            .And.Contain("differ by at most 1.0E+000");
    }

    [Fact]
    public void Another_choice_on_rebuilding_is_named_with_the_problems()
    {
        ReadDifference.Describe(Read(), Read(order: Enumerable.Range(0, 6).Reverse().ToList()))
            .Should().Contain("shape keys same").And.Contain("build orders DIFFER").And.Contain("fallback meshes same");
        ReadDifference.Describe(Read(), Read(fallback: Triangle(), problems: "off")).Should().Contain("shape keys same")
            .And.Contain("build orders same").And.Contain("fallback meshes DIFFER").And.Contain("problems DIFFER, first [], second [off]");
    }

    [Fact]
    public void A_read_without_geometry_is_described_by_its_problems() =>
        ReadDifference.Describe(Read(), new ReadDifference.Read(null, new Dictionary<string, GeometryBlob>(), new[] { "gone" }))
            .Should().Contain("in the second: no").And.Contain("second [gone]");
}
