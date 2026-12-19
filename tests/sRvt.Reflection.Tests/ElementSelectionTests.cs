using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

public class ElementSelectionTests
{
    private class Host;

    private sealed class Wall : Host;

    private sealed class Door;

    private static readonly (string Id, Type Type, string? Category)[] Elements =
    [
        ("w1", typeof(Wall), "OST_Walls"), ("w2", typeof(Wall), "OST_Walls"), ("h", typeof(Host), "OST_Floors"),
        ("d", typeof(Door), "OST_Doors"), ("x", typeof(Door), null), ("v", typeof(Door), "OST_Views")
    ];

    /// <summary>The view v shows w1 and d.</summary>
    private static IEnumerable<string> Selected(ScopeSelection selection)
    {
        var match = new ElementSelection(selection, c => c == "OST_WallsAlias" ? "OST_Walls" : c, () => ["w1", "d"]);
        return Elements.Where(e => match.Contains(e.Id, e.Type, () => e.Category)).Select(e => e.Id);
    }

    [Fact]
    public void Each_list_selects_what_matches_any_of_its_entries()
    {
        Selected(new ScopeSelection { Classes = [typeof(Wall).FullName!, typeof(Door).FullName!] }).Should().Equal("w1", "w2", "d", "x", "v");
        Selected(new ScopeSelection { Classes = [typeof(Host).FullName!] }).Should().Equal(["w1", "w2", "h"], "derived classes are included");
        Selected(new ScopeSelection { Categories = ["OST_WallsAlias", "OST_Doors"] }).Should().Equal("w1", "w2", "d");
        Selected(new ScopeSelection { Views = ["v"] }).Should().Equal(["w1", "d", "v"], "the view itself is included");
        Selected(new ScopeSelection { UniqueIds = ["h", "x"] }).Should().Equal("h", "x");
    }

    private enum Categories
    {
        INVALID = -1,
        OST_Walls = -2000011,
        OST_Doors = -2000023
    }

    [Fact]
    public void Only_a_class_of_element_can_be_selected()
    {
        ElementSelection.IsElementClass(typeof(Wall), typeof(Host)).Should().BeTrue();
        ElementSelection.IsElementClass(typeof(Host), typeof(Host)).Should().BeTrue();
        ElementSelection.IsElementClass(typeof(Door), typeof(Host)).Should().BeFalse("a type such as XYZ is not an element");
        ElementSelection.IsElementClass(null, typeof(Host)).Should().BeFalse();
    }

    [Theory]
    [InlineData("OST_Walls", true)]
    [InlineData("INVALID", false)]
    [InlineData("-2000011", false)]
    [InlineData("OST_Walls, OST_Walls", false)]
    [InlineData("ost_walls", false)]
    [InlineData("OST_Other", false)]
    public void Only_the_name_of_a_real_category_can_be_selected(string name, bool valid)
    {
        ElementSelection.IsCategoryName<Categories>(name).Should().Be(valid);
    }

    [Fact]
    public void An_element_matches_every_list_that_is_given()
    {
        Selected(new ScopeSelection { Classes = [typeof(Wall).FullName!], Views = ["v"] }).Should().Equal("w1");
        Selected(new ScopeSelection { Categories = ["OST_Walls"], UniqueIds = ["w2", "d"] }).Should().Equal("w2");
        Selected(new ScopeSelection { Categories = ["OST_Walls"], Classes = [typeof(Door).FullName!] }).Should().BeEmpty();
    }
}
