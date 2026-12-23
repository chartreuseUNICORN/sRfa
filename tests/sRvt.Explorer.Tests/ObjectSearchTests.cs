namespace sRvt.Explorer.Tests;

public sealed class ObjectSearchTests
{
    private const string Guid = "ffffffff-0000-4000-8000-0000000000ff-";

    [Fact]
    public void The_likeliest_comes_first()
    {
        ObjectRow[] rows =
        [
            Row(1, "2x1x0x0", "Fuzzy"),
            Row(2, "Other", "Has.2100"),
            Row(3, "Type 2100 A"),
            Row(4, "2100 A"),
            Row(5, "2100"),
            Row(21007, "Id starts"),
            Row(2100, "Id"),
            Row(6, "Nothing")
        ];

        Names(ObjectSearch.Find(rows, "2100", true, 100)).Should().Equal("Id", "Id starts", "2100", "2100 A", "Type 2100 A", "Other", "2x1x0x0");
    }

    [Theory]
    [InlineData("bscw", true)]
    [InlineData("BSCW", true)]
    [InlineData("bw", false)] // two letters are in nearly everything
    [InlineData("wsb", false)]
    [InlineData("basic 1f", true)]
    [InlineData("basic none", false)]
    [InlineData("walls basic", true)]
    [InlineData("", true)]
    public void Every_word_must_match_and_letters_may_be_left_out_of_three_or_more(string text, bool found) =>
        ObjectSearch.Find([Row(31, "Basic Wall", category: "OST_Walls")], text, true, 100).Total.Should().Be(found ? 1 : 0);

    [Fact]
    public void Fuzzy_matches_come_after_all_others()
    {
        ObjectRow[] rows = [Row(1, "Duct accessory tag"), Row(2, "x", category: "OST_Ducts"), Row(3, "Drum")];

        Names(ObjectSearch.Find([Row(4, "Double unit crate"), .. rows], "duct", true, 100)).Should().Equal("Duct accessory tag", "x", "Double unit crate");
    }

    [Fact]
    public void The_namespace_of_Revit_is_not_searched()
    {
        ObjectRow[] rows = [Row(1, "x", "Autodesk.Revit.DB.Wall"), Row(2, "Revit link", "Autodesk.Revit.DB.RevitLinkInstance")];

        Names(ObjectSearch.Find(rows, "revit", true, 100)).Should().Equal("Revit link");
        Names(ObjectSearch.Find(rows, "wall", true, 100)).Should().Equal("x");
    }

    [Fact]
    public void Several_words_that_are_the_name_come_before_the_same_words_apart()
    {
        ObjectRow[] rows = [Row(1, "Basic Curtain Wall"), Row(2, "Basic Wall")];

        Names(ObjectSearch.Find(rows, "basic  wall", true, 100)).Should().Equal("Basic Wall", "Basic Curtain Wall");
    }

    [Fact]
    public void The_limit_is_for_all_classes_together_and_the_totals_are_not_cut()
    {
        ObjectRow[] rows = [Row(1, "Pump A", "One"), Row(2, "Pump", "Two"), Row(3, "Pump B", "One"), Row(4, "Pump stub", "Two", stub: true)];

        var result = ObjectSearch.Find(rows, "pump", stubs: false, limit: 2);

        result.Total.Should().Be(3);
        result.Groups.Select(g => (g.Class, g.Total)).Should().Equal(("Two", 1), ("One", 2));
        Names(result).Should().Equal("Pump", "Pump A");
        ObjectSearch.Find(rows, "pump", stubs: true, limit: 2).Total.Should().Be(4);
    }

    [Theory]
    [InlineData("A", "A")] // itself
    [InlineData("B", "A")] // through another
    public void A_class_that_derives_from_itself_does_not_go_round_for_ever(string baseOfA, string baseOfB)
    {
        var types = new Dictionary<string, TypeDef> { ["A"] = new() { Base = baseOfA }, ["B"] = new() { Base = baseOfB } };

        var hierarchy = ClassHierarchy.Of([new Group("A", 2, 1), new Group("B", 1, 0)], types).ToDictionary(c => c.Name);

        hierarchy.Should().HaveCount(2);
        foreach (var start in hierarchy.Values)
        {
            var steps = 0;
            for (var at = start; at.Base is not null; at = hierarchy[at.Base])
                (++steps).Should().BeLessThan(3);
        }
    }

    private static ObjectRow Row(uint id, string name, string type = "Class", string? category = null, bool stub = false) =>
        new($"{Guid}{id:x8}", type, category, name, stub, false);

    private static IEnumerable<string?> Names(SearchResult result) => result.Groups.SelectMany(g => g.Rows).Select(r => r.Name);
}
