using System.Collections.Generic;
using sRvt.Geometry;

namespace sRvt.Reflection.Tests;

public class RuledConversionTests
{
    private static readonly ValueNode Point = ValueNode.FromObject("XYZ", new Dictionary<string, ValueNode> { ["X"] = ValueNode.FromDouble(1) });
    private static readonly ValueNode Curve = ValueNode.FromObject("Arc", new Dictionary<string, ValueNode> { ["Radius"] = ValueNode.FromDouble(2) });

    [Fact]
    public void A_point_first_becomes_second_and_the_parametric_normal_turns_around()
    {
        var surface = ValueNode.FromObject("Ruled", new Dictionary<string, ValueNode>
        {
            ["GetFirstProfilePoint"] = Point, ["GetFirstProfileCurve"] = ValueNode.Null(), ["GetSecondProfileCurve"] = Curve,
            ["HasFirstProfilePoint"] = ValueNode.FromBool(true), ["HasSecondProfilePoint"] = ValueNode.FromBool(false),
            ["Matches"] = ValueNode.FromBool(true)
        });

        var result = RuledConversion.CurveFirst(surface, "Matches")!;

        result.TypeName.Should().Be("Ruled");
        result.Members!.Keys.Should().BeEquivalentTo(
            "GetSecondProfilePoint", "GetSecondProfileCurve", "GetFirstProfileCurve", "HasFirstProfilePoint", "HasSecondProfilePoint", "Matches");
        result.Members["GetSecondProfilePoint"].Should().BeSameAs(Point);
        result.Members["GetFirstProfileCurve"].Should().BeSameAs(Curve);
        result.Members["HasFirstProfilePoint"].AsBool.Should().BeFalse();
        result.Members["HasSecondProfilePoint"].AsBool.Should().BeTrue();
        result.Members["Matches"].AsBool.Should().BeFalse();
        surface.Members!["Matches"].AsBool.Should().BeTrue("the input is not changed");
    }

    [Fact]
    public void A_curve_first_has_no_conversion()
    {
        RuledConversion.CurveFirst(ValueNode.FromObject("Ruled", new Dictionary<string, ValueNode>
        {
            ["GetFirstProfileCurve"] = Curve, ["GetSecondProfilePoint"] = Point
        }), "Matches").Should().BeNull();
    }
}
