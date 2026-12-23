using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

/// <summary>What is recorded where a reference leads into a link.</summary>
public class LinkReferenceTests
{
    [Theory]
    [InlineData("FamilyInstance", "RevitLinkInstance", true)]
    [InlineData("FamilyInstance", "CADLinkType", true)]
    [InlineData("Dimension", "PointCloudInstance", true)]
    [InlineData("FamilyInstance", "Wall", false)]
    [InlineData("RevitLinkInstance", "RevitLinkType", false)]
    [InlineData("ImportInstance", "CADLinkType", false)]
    [InlineData("RevitLinkInstance", "Level", false)]
    public void A_reference_enters_a_link_from_an_element_that_is_no_part_of_one(string from, string to, bool enters) =>
        LinkReference.Enters("Autodesk.Revit.DB." + from, "Autodesk.Revit.DB." + to).Should().Be(enters);

    [Fact]
    public void An_element_without_a_source_enters_too() =>
        LinkReference.Enters(null, "Autodesk.Revit.DB.RevitLinkType").Should().BeTrue();

    [Fact]
    public void The_text_has_the_id_the_name_and_the_class()
    {
        LinkReference.Text(354127, "Site.rvt : 2", "Autodesk.Revit.DB.RevitLinkInstance").Should().Be("(354127)Site.rvt : 2 <RevitLinkInstance>");
        LinkReference.Text(7, null, "Autodesk.Revit.DB.Mechanical.Duct").Should().Be("(7) <Duct>");
        LinkReference.NotLoaded(7).Should().Be("(7) <link not loaded>");
    }
}
