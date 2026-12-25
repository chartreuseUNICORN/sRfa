using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using sRvt.Capture.Project;
using sRvt.Reflection.Walker;

namespace sRvt.Reflection.Tests;

/// <summary>The parts of the readers for views, tables and other getters with an argument that need no Revit.</summary>
public class ReadyMadeTests
{
    private sealed class Paint(int? shade)
    {
        public bool IsValid => shade is not null;
        public int Shade => shade ?? throw new InvalidOperationException();
    }

    private sealed class SamePaint : IEqualityComparer<Paint>
    {
        public bool Equals(Paint? x, Paint? y) => x!.IsValid == y!.IsValid && (!x.IsValid || x.Shade == y.Shade);
        public int GetHashCode(Paint obj) => 0;
    }

    private class Settings
    {
        public int Weight { get; set; } = -1;
        public bool Visible { get; set; } = true;
        public Paint Line { get; set; } = new(null);
        public bool IsValidObject { get; set; }
        public Func<int>? Discipline;
        public int GetDiscipline() => Discipline is null ? throw new InvalidOperationException() : Discipline();
        public int GetFor(int argument) => argument;
        public Settings SetWeight(int weight) => throw new NotSupportedException();
    }

    private static ValueNode Encode(object? value) => new ObjectWalker().Walk(value);

    private static Dictionary<string, ValueNode>? DifferencesOf(Settings settings) =>
        new Differences<Settings>(new Settings(), new SamePaint()).Of(settings, Encode);

    [Fact]
    public void Settings_like_new_ones_have_no_differences()
    {
        DifferencesOf(new Settings { IsValidObject = true }).Should().BeNull(
            "an invalid color is another object, a getter throws in both, and whether the object is alive is no setting");
    }

    [Fact]
    public void Only_what_differs_from_new_settings_is_recorded()
    {
        DifferencesOf(new Settings { Weight = 5, Line = new Paint(7) })!.Should().HaveCount(2)
            .And.ContainKey("Line").And.Subject["Weight"].Should().BeEquivalentTo(ValueNode.FromInteger(5));
        DifferencesOf(new Settings { Discipline = () => 3 })!.Should().ContainSingle().Which.Key.Should().Be("GetDiscipline");
    }

    [Fact]
    public void A_setting_that_throws_otherwise_than_a_new_one_is_an_error_in_its_place()
    {
        var found = DifferencesOf(new Settings { Weight = 5, Discipline = () => throw new NotSupportedException() })!;

        found["GetDiscipline"].Should().BeEquivalentTo(ValueNode.Error("System.NotSupportedException"));
        found.Should().ContainKey("Weight");
    }

    [Fact]
    public void A_value_that_cannot_be_compared_is_recorded_and_not_lost()
    {
        new Differences<Settings>(new Settings()).Of(new Settings(), Encode)!.Should().ContainSingle().Which.Key.Should().Be("Line");
    }

    [Fact]
    public void A_map_leaves_out_defaults_and_keeps_an_error_in_its_entry()
    {
        var keyed = new List<int>();

        var map = ReadyMade.MapOver(Enumerable.Range(0, 4), i => { keyed.Add(i); return "k" + i; }, i => i switch
        {
            1 => ValueNode.FromBool(true),
            2 => throw new TargetInvocationException(new FormatException()),
            _ => null
        });

        map.Kind.Should().Be(ValueKinds.Map);
        map.Entries.Should().HaveCount(2);
        map.Entries!["k1"].Should().BeEquivalentTo(ValueNode.FromBool(true));
        map.Entries["k2"].Should().BeEquivalentTo(ValueNode.Error("System.FormatException"), "the reader's own way of calling is not what failed");
        keyed.Should().Equal([1, 2], "naming an element costs a call, and most have no entry");
        ReadyMade.OrNothing(map).Should().BeSameAs(map);
    }

    [Fact]
    public void A_map_without_entries_is_a_map()
    {
        var map = ReadyMade.MapOver(new[] { 1 }, i => "k", _ => null);

        map.Kind.Should().Be(ValueKinds.Map, "it says that everything was asked and is default");
        map.Entries.Should().BeEmpty();
        ReadyMade.OrNothing(map).Should().BeNull();
    }

    [Fact]
    public void Merged_cells_have_one_text_and_the_covered_ones_are_null()
    {
        // Rows 1 to 2 and columns 0 to 2; the first two cells of row 1 are one.
        var rows = TableCells.Read((1, 2), (0, 2), (r, c) => r == 1 && c == 1 ? (1, 0) : (r, c),
            (r, c) => (r, c) switch { (1, 0) => "Room", (2, 1) => null, (2, 2) => throw new InvalidOperationException(), _ => r + "/" + c }).Items!;

        rows.Should().HaveCount(2).And.OnlyContain(r => r.Kind == ValueKinds.List && r.Items!.Count == 3);
        rows[0].Items!.Select(c => c.Kind).Should().Equal(ValueKinds.String, ValueKinds.Null, ValueKinds.String);
        rows[0].Items![0].AsString.Should().Be("Room");
        rows[1].Items!.Select(c => c.AsString).Should().Equal("2/0", "", null);
        rows[1].Items![2].Should().BeEquivalentTo(ValueNode.Error("System.InvalidOperationException"));
    }

    [Fact]
    public void A_cell_merged_with_the_row_above_is_null()
    {
        var rows = TableCells.Read((0, 1), (0, 0), (_, c) => (0, c), (r, _) => "row " + r).Items!;

        rows.Select(r => r.Items!.Single().AsString).Should().Equal("row 0", null);
    }

    [Fact]
    public void A_dictionary_of_any_type_gives_its_entries()
    {
        System.Collections.IEnumerable[] maps =
        [
            new Dictionary<string, int> { ["a"] = 1 },
            new SortedList<string, int> { ["a"] = 1 },
            new System.Collections.Hashtable { ["a"] = 1 },
            new System.Dynamic.ExpandoObject().With("a", 1)
        ];

        foreach (var map in maps)
        {
            ReadyMade.IsMap(map).Should().BeTrue("{0} is one", map.GetType());
            ReadyMade.EntriesOf(map).Should().Equal([("a", (object?)1)], "{0} has it", map.GetType());
        }

        ReadyMade.IsMap(new List<int> { 1 }).Should().BeFalse();
        ReadyMade.IsMap("text").Should().BeFalse();
    }
}

file static class Maps
{
    /// <summary>An ExpandoObject is a generic dictionary and not an IDictionary.</summary>
    public static System.Dynamic.ExpandoObject With(this System.Dynamic.ExpandoObject map, string key, object value)
    {
        ((IDictionary<string, object?>)map)[key] = value;
        return map;
    }
}
