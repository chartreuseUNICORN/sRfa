using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Capture.Project;
using sRvt.Reflection.Tests.FakeApi;

namespace sRvt.Reflection.Tests;

/// <summary>What a typed collector query selects, and the classes a person can choose from.</summary>
public class CollectorQueryTests
{
    /// <summary>The active view shows w1 and t1.</summary>
    internal static ModelInventory Inventory(IEnumerable<string>? shown) => new(
        [
            new("w1", typeof(Wall), false, "OST_Walls", "Walls"),
            new("w2", typeof(CurtainWall), false, "OST_Walls", "Walls"),
            new("t1", typeof(WallType), true, "OST_Walls", "Walls"),
            new("p1", typeof(FakeApi.Other.Pipe), false, "OST_PipeCurves", "Pipes"),
            new("e1", typeof(Element), false, "OST_Lines", "Lines"),
            new("i1", typeof(ProjectInfo), false, "OST_ProjectInformation", "Project Information")
        ],
        typeof(Element), [typeof(Element), typeof(Wall), typeof(CurtainWall), typeof(WallType), typeof(ProjectInfo), typeof(FakeApi.Other.Pipe), typeof(FakeApi.Another.Pipe)],
        name => name is "OST_Walls" or "OST_PipeCurves" or "OST_Lines" or "OST_Doors" ? name : null, () => shown);

    private static ModelInventory Model => Inventory(["w1", "t1"]);

    [Theory]
    [InlineData("OfCategory(BuiltInCategory.OST_Walls)", "w1,w2,t1")]
    [InlineData(".OfCategory(OST_Walls).WhereElementIsNotElementType()", "w1,w2")]
    [InlineData("OfCategory(BuiltInCategory.OST_Walls).WhereElementIsElementType()", "t1")]
    [InlineData("new FilteredElementCollector(doc)\n  .OfClass(typeof(Wall))\n  .ToElements();", "w1,w2")]
    [InlineData("var walls = new Autodesk.Revit.DB.FilteredElementCollector(uidoc.Document).OfClass( typeof( CurtainWall ) ).ToElementIds()", "w2")]
    [InlineData("new FilteredElementCollector(doc, doc.ActiveView.Id)", "w1,t1")]
    [InlineData("new FilteredElementCollector(doc, doc.ActiveView.Id).WhereElementIsNotElementType()", "w1")]
    [InlineData("OfClass(typeof(CurtainWall)).UnionWith(new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_PipeCurves))", "w2,p1")]
    [InlineData("OfClass(typeof(WallType)).UnionWith(OfClass(typeof(Wall))).WhereElementIsNotElementType()", "w1,w2")]
    [InlineData("OfCategory(BuiltInCategory.OST_Doors)", "")]
    public void A_query_selects_as_the_collector_does(string query, string expected) =>
        string.Join(",", CollectorQuery.Select(query, Model)).Should().Be(expected);

    [Theory]
    [InlineData("", "Type a query")]
    [InlineData("new FilteredElementCollector(doc)", "no filter")]
    [InlineData("OfClass(typeof(wall))", "'wall' is not a class")]
    [InlineData("OfClass(typeof(Pipe))", "can be * or *")]
    [InlineData("OfClass(Wall)", "takes a class")]
    [InlineData("OfClass(typeof(Wall)", "'\\)' is missing")]
    [InlineData("OfCategory(BuiltInCategory.OST_Nothing)", "'OST_Nothing' is not a built-in category")]
    [InlineData("OfClass(typeof(Wall)).Where(e => e.Name == \"x\")", "cannot be used here")]
    [InlineData("OfClass(typeof(Wall)).FirstElement()", "'FirstElement' is not supported")]
    [InlineData("new FilteredElementCollector(doc, view.Id)", "only one is doc.ActiveView.Id")]
    [InlineData("OfClass(typeof(Wall)) OfClass(typeof(Wall))", "not expected after the end")]
    [InlineData("new Thing(doc).OfClass(typeof(Wall))", "'Thing' is not FilteredElementCollector")]
    public void Anything_else_is_refused_and_says_why(string query, string message)
    {
        var act = () => CollectorQuery.Select(query, Model);

        act.Should().Throw<FormatException>().WithMessage($"*{message.Replace("\\", "")}*");
    }

    [Fact]
    public void A_view_that_cannot_say_what_it_shows_is_a_problem_and_not_an_empty_result()
    {
        var act = () => CollectorQuery.Select("new FilteredElementCollector(doc, doc.ActiveView.Id)", Inventory(null));

        act.Should().Throw<FormatException>().WithMessage("*active view*");
    }

    [Fact]
    public void The_classes_are_those_present_with_what_selecting_them_selects()
    {
        Model.Classes.Select(c => (c.Name, c.Count)).Should().Equal(
            ("CurtainWall", 1), ("Pipe", 1), ("ProjectInfo", 1), ("Wall", 2), ("WallType", 1));
        Model.Unclassified.Should().Be(1, "the base class is not offered, because it selects everything");
        Model.Count([typeof(Wall).FullName!, typeof(CurtainWall).FullName!]).Should().Be(2, "nothing counts twice");
    }

    [Theory]
    [InlineData("", 5)]
    [InlineData("wall", 3)]
    [InlineData("PIPES", 1)]
    [InlineData("type walls", 1)]
    [InlineData("nothing", 0)]
    public void A_search_finds_a_class_by_its_name_or_by_a_category(string search, int found) =>
        Model.Classes.Count(c => c.Matches(search)).Should().Be(found);
}
