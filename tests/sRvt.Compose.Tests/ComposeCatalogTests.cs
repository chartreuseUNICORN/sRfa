using System.IO;
using sRvt.Serialization;
using static sRvt.Compose.Tests.Samples;

namespace sRvt.Compose.Tests;

public class ComposeCatalogTests
{
    private const string Guid = "11111111-2222-4333-8444-555555555555-";
    private const string Ground = Guid + "00000137"; // 311
    private const string Roof = Guid + "00000c1c"; // 3100

    private static readonly DocumentCapture Source = Capture(
        [Level(Roof, "Roof"), LevelOfType(Ground, "Ground Floor", "head"), LevelType("head", "Main Level Head"), Material(Guid + "00000138", "Roof tile"), .. LineStyle("Ground line")]);

    private readonly ComposeCatalog _catalog = new(Source);

    [Fact]
    public void Candidates_are_grouped_by_class_and_sorted_by_name()
    {
        _catalog.Find("").Select(c => (c.Title, c.Total, string.Join("|", c.Items.Select(i => i.Label)))).Should().Equal(
            ("Category: line style", 1, "Ground line"),
            ("Level", 2, "Ground Floor [311]|Roof [3100]"),
            ("LevelType", 1, "Main Level Head"));
        _catalog.Count.Should().Be(4);
    }

    [Theory]
    [InlineData("ROOF", "Roof")]
    [InlineData("floor ground", "Ground Floor")]
    [InlineData("311", "Ground Floor")]
    [InlineData("31", "Ground Floor|Roof")]
    [InlineData("ground 311", "Ground Floor")]
    [InlineData("11", "")]
    [InlineData("level", "Main Level Head")]
    public void A_search_is_by_words_in_the_name_or_the_start_of_the_element_id(string search, string names)
    {
        string.Join("|", _catalog.Find(search).SelectMany(c => c.Items).Select(i => i.Name)).Should().Be(names);
    }

    [Fact]
    public void A_search_keeps_the_total_of_the_class()
    {
        var level = _catalog.Find("roof").Single();

        (level.Items.Count, level.Total).Should().Be((1, 2));
    }

    [Fact]
    public void What_cannot_be_created_is_counted_and_not_offered()
    {
        var stub = Level("stub", "Stub");
        stub.Item2.Stub = true;
        var catalog = new ComposeCatalog(Capture(stub, Material("m", "Brick"), View("plan", "ViewPlan", "FloorPlan", template: false),
            View("template", "ViewPlan", "FloorPlan", template: true), ("info", new Node { Class = Db + "ProjectInfo", Name = "Information" })));

        catalog.Find("").Should().BeEmpty();
        catalog.CountOthers("").Should().Be(5);
        catalog.CountOthers("brick").Should().Be(1);
    }

    [Fact]
    public void A_graphics_style_is_neither_offered_nor_counted_because_it_comes_with_its_line_style()
    {
        var catalog = new ComposeCatalog(Capture(LineStyle("Dash")));

        (catalog.Count, catalog.CountOthers("")).Should().Be((1, 0));
        catalog.Uses($"Category:{Lines}/Dash").Should().BeEmpty();
    }

    [Fact]
    public void Uses_names_what_a_candidate_refers_to_and_whether_it_can_be_created()
    {
        var level = LevelOfType("level", "Level 1", "head");
        level.Item2.Members["Material"] = ValueNode.FromRef("brick");
        // It is not comparable, so Compose does not write it either.
        level.Item2.Members["FindAssociatedPlanViewId"] = ValueNode.FromRef("plan");
        var catalog = new ComposeCatalog(Capture(level, LevelType("head", "Head"), Material("brick", "Brick"), View("plan", "ViewPlan", "FloorPlan", template: false)));

        catalog.Uses("level").Select(u => (u.Name, u.CanCreate)).Should().Equal(("Head", true), ("Brick", false));
    }

    [Fact]
    public void Everything_offered_can_be_composed()
    {
        var keys = _catalog.Find("").SelectMany(c => c.Items).Select(i => i.Key).ToList();

        var result = Composer.Compose(new ComposeRequest(_catalog.Source, keys), new FakeDocument());

        result.Entries.Where(e => keys.Contains(e.SourceKey)).Should().HaveCount(4).And.OnlyContain(e => e.Outcome == ComposeOutcome.Created);
    }

    // ---- reading ----

    [Theory]
    [InlineData(".project.json")]
    [InlineData(".project.zip")]
    public void A_file_is_read_with_every_object_but_only_the_geometry_that_could_be_needed(string extension)
    {
        var wall = new Node { Class = Db + "Wall", Name = "Wall", Geometry = new NodeGeometry() };
        var level = Level(Ground, "Ground Floor");
        level.Item2.Geometry = new NodeGeometry();
        InFolder(folder =>
        {
            var path = Path.Combine(folder, "model" + extension);
            DocumentCaptureFile.Save(Capture((Roof, wall), level), path);

            var read = ComposeSource.Read(path);

            read.Source.Should().Be("Source");
            read.Nodes.Keys.Should().BeEquivalentTo(Roof, Ground);
            read.Nodes[Roof].Geometry.Should().BeNull();
            read.Nodes[Ground].Geometry.Should().NotBeNull();
            CanonicalJson.Serialize(read.Nodes[Ground]).Should().Be(CanonicalJson.Serialize(level.Item2));
        });
    }

    [Fact]
    public void A_family_file_is_refused()
    {
        var act = () => ComposeSource.Read("door.family.json");

        act.Should().Throw<InvalidDataException>().WithMessage("This is a family file*");
    }

    private static void InFolder(Action<string> work)
    {
        var folder = Directory.CreateTempSubdirectory("srvt-compose-").FullName;
        try
        {
            work(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
