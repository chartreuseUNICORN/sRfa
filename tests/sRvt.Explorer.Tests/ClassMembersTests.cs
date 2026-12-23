namespace sRvt.Explorer.Tests;

public sealed class ClassMembersTests
{
    private static readonly Dictionary<string, TypeDef> Types = new()
    {
        ["Element"] = new(), ["Curve"] = new() { Base = "Element" }, ["Duct"] = new() { Base = "Curve" }, ["Pipe"] = new() { Base = "Curve" },
        ["Datum"] = new() { Base = "Element" }, ["Level"] = new() { Base = "Datum" }
    };

    private static readonly Dictionary<string, HashSet<string>> Members = new()
    {
        ["Duct"] = ["Id", "System", "DuctType"], ["Pipe"] = ["Id", "System", "PipeType"], ["Level"] = ["Id", "Elevation"]
    };

    [Fact]
    public void A_member_is_put_at_the_highest_base_below_which_every_class_has_it() =>
        Groups("Duct", "Id", "System", "DuctType").Should().Equal("Element: Id", "Curve: System", "Duct: DuctType");

    [Fact]
    public void Both_are_given_where_no_other_class_tells_two_bases_apart() =>
        Groups("Level", "Id", "Elevation").Should().Equal("Element: Id", "Datum|Level: Elevation");

    [Fact]
    public void A_member_that_no_sampled_object_had_belongs_to_the_class_itself() =>
        Groups("Duct", "Id", "New").Should().Equal("Element: Id", "Duct: New");

    [Fact]
    public void A_class_that_the_capture_names_for_a_member_is_used() =>
        new ClassMembers(Types, Members).Groups("Duct", ["Id", "Flow"], new Dictionary<string, string> { ["Flow"] = "Curve" })
            .Select(g => $"{string.Join('|', g.Classes)}: {string.Join(',', g.Members)}").Should().Equal("Element: Id", "Curve: Flow");

    [Fact]
    public void A_type_that_the_capture_does_not_describe_has_no_groups()
    {
        Groups("Wall", "Id").Should().BeEmpty();
        new ClassMembers(null, Members).Groups("Duct", ["Id"]).Should().BeEmpty();
    }

    [Fact]
    public void A_type_that_derives_from_itself_ends()
    {
        var types = new Dictionary<string, TypeDef> { ["A"] = new() { Base = "B" }, ["B"] = new() { Base = "A" } };

        new ClassMembers(types, new() { ["A"] = ["X"] }).Groups("A", ["X"]).Should().ContainSingle();
    }

    private static IEnumerable<string> Groups(string type, params string[] members) =>
        new ClassMembers(Types, Members).Groups(type, members).Select(g => $"{string.Join('|', g.Classes)}: {string.Join(',', g.Members)}");
}
