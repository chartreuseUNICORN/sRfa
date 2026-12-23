using System.Collections.Generic;
using System.Linq;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

/// <summary>Which elements a drill depth adds.</summary>
public class ReferenceDrillTests
{
    private static ValueNode Ref(string key) => ValueNode.FromRef(key);

    private static ValueNode List(params ValueNode[] items) => new() { Kind = ValueKinds.List, Items = [.. items] };

    private static ValueNode Object(string member, ValueNode value) =>
        ValueNode.FromObject("T", new Dictionary<string, ValueNode> { [member] = value });

    private static Node Of(string @class, params (string Name, ValueNode Value)[] members) => new()
    {
        Class = "Autodesk.Revit.DB." + @class, Members = members.ToDictionary(m => m.Name, m => m.Value)
    };

    [Fact]
    public void What_an_element_names_defines_it_and_what_it_lists_does_not()
    {
        var node = Of("Mechanical.Duct",
            ("GetTypeId", Ref("type")),
            ("DuctNetwork", List(Ref("another duct"))),
            ("GetHostIds", List(Ref("host"))),
            ("Layers", List(Object("MaterialId", Ref("material")))),
            ("ConnectorManager", Object("Connectors", List(Object("AllRefs", List(Object("Owner", Ref("neighbour")))), Object("MEPSystem", Ref("system"))))));
        node.Parameters.Add(new ParameterEntry { Value = Ref("level") });

        ReferenceDrill.DefiningReferences(node).Should().BeEquivalentTo("type", "host", "material", "system", "level");
    }

    [Fact]
    public void The_room_an_instance_stands_in_does_not_define_it_and_the_room_a_tag_shows_does()
    {
        ReferenceDrill.DefiningReferences(Of("FamilyInstance", ("Room", Ref("room")))).Should().BeEmpty();
        ReferenceDrill.DefiningReferences(Of("Architecture.RoomTag", ("Room", Ref("room")))).Should().Equal("room");
    }

    [Theory]
    [InlineData(1, "type")]
    [InlineData(2, "type,family")]
    [InlineData(3, "type,family,category")]
    [InlineData(9, "type,family,category")]
    public void The_depth_is_the_most_levels_that_are_added(int depth, string expected)
    {
        var model = new Dictionary<string, Node>
        {
            ["instance"] = Of("FamilyInstance", ("GetTypeId", Ref("type"))),
            ["type"] = Of("FamilySymbol", ("Family", Ref("family")), ("Self", Ref("type"))),
            ["family"] = Of("Family", ("Back", Ref("instance")), ("X", Ref("category"))),
            ["category"] = Of("Element")
        };

        Added(new ReferenceDrill(depth), model, "instance").Should().Equal(expected.Split(','));
    }

    /// <summary>The first start refers to the second, which is read after it: its own references are still at level 1.</summary>
    [Fact]
    public void A_start_that_another_start_refers_to_is_a_start()
    {
        var model = new Dictionary<string, Node>
        {
            ["door"] = Of("FamilyInstance", ("Host", Ref("wall"))),
            ["wall"] = Of("Wall", ("GetTypeId", Ref("wall type"))),
            ["wall type"] = Of("WallType")
        };

        Added(new ReferenceDrill(1), model, "door", "wall").Should().Equal("wall type");
    }

    [Fact]
    public void The_material_of_a_face_counts_from_the_element_that_has_it_and_only_when_that_was_read()
    {
        var drill = new ReferenceDrill(1);
        drill.Read("wall", Of("Wall"));
        drill.Next().Should().BeEmpty();

        drill.Reach("wall", ["paint"]);
        drill.Reach("not read", ["other"]);

        drill.Next().Should().Equal("paint");
        drill.Read("paint", Of("Material", ("AppearanceAssetId", Ref("asset"))));
        drill.Next().Should().BeEmpty("the asset is a second level");
        drill.HasRead("paint").Should().BeTrue();
        drill.HasRead("asset").Should().BeFalse();
    }

    [Theory]
    [InlineData("Autodesk.Revit.DB.RevitLinkInstance", true)]
    [InlineData("Autodesk.Revit.DB.RevitLinkType", true)]
    [InlineData("Autodesk.Revit.DB.CADLinkType", true)]
    [InlineData("Autodesk.Revit.DB.Wall", false)]
    [InlineData(null, false)]
    public void A_link_is_known_by_its_class(string? name, bool link) => ReferenceDrill.IsLink(name).Should().Be(link);

    /// <summary>What <c>ProjectCapture</c> does with a drill, with a dictionary for the document.</summary>
    private static List<string> Added(ReferenceDrill drill, Dictionary<string, Node> model, params string[] starts)
    {
        foreach (var start in starts)
            drill.Read(start, model[start]);
        var added = new List<string>();
        while (drill.Next() is { Count: > 0 } keys)
        {
            foreach (var key in keys.Where(k => !drill.HasRead(k)))
            {
                drill.Read(key, model[key]);
                added.Add(key);
            }
        }

        return added;
    }
}
