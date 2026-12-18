using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Identity;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Identity;

/// <summary>Issue 22, step 5: the remap table, and rewriting every reference through it.</summary>
public class RemapTableTests
{
    private static RemapTable Table(params (string Source, string Target)[] entries)
    {
        var table = new RemapTable();
        foreach (var (source, target) in entries)
            table.Add(source, target);
        return table;
    }

    private static Node WithMember(ValueNode value) => new() { Members = { ["M"] = value } };

    /// <summary>The issue's done-when, without Revit: a template, its filter, patterns and styles, into another document.</summary>
    [Fact]
    public void Captures_with_the_same_styles_and_different_ids_map_fully()
    {
        var source = StyleCapture.Create("aaaaaaaa", "Source");
        var target = StyleCapture.Create("bbbbbbbb", "Target");
        var resolver = new KeyResolver(new CaptureKeyIndex(source), new CaptureKeyIndex(target));

        var table = new RemapTable();
        foreach (var nodeKey in source.Nodes.Keys)
        {
            var resolution = resolver.Resolve(nodeKey);
            resolution.Outcome.Should().Be(ResolutionOutcome.Matched, nodeKey);
            table.Add(nodeKey, resolution.TargetId!);
        }

        table.Entries.Values.Should().BeEquivalentTo(target.Nodes.Keys);
        foreach (var pair in source.Nodes)
        {
            var rewritten = table.Rewrite(pair.Value);

            rewritten.Unresolved.Should().BeEmpty();
            CanonicalJson.Serialize(rewritten.Node).Should().Be(CanonicalJson.Serialize(target.Nodes[table.Entries[pair.Key]]))
                .And.NotContain("aaaaaaaa");
        }
    }

    [Fact]
    public void A_contradictory_entry_is_a_conflict_and_the_first_is_kept()
    {
        var table = Table(("s", "t1"), ("s", "t1"), ("other", "t1"));

        table.Invoking(t => t.Add("s", "t2")).Should().Throw<InvalidOperationException>().WithMessage("*'s'*'t1'*'t2'*");
        table.Entries.Should().Equal(new Dictionary<string, string> { ["s"] = "t1", ["other"] = "t1" });
    }

    /// <summary>The sample holds every value kind and slot, so a slot the copy drops shows up here.</summary>
    [Fact]
    public void Everything_but_the_refs_is_copied_and_the_source_is_not_changed()
    {
        var capture = SampleCapture.Populated();
        var before = CanonicalJson.Serialize(capture);
        var wall = capture.Nodes[SampleCapture.WallId];

        var rewritten = Table((SampleCapture.TypeId, "new type"), (SampleCapture.LevelId, "new level")).Rewrite(wall);

        rewritten.Unresolved.Should().BeEmpty();
        CanonicalJson.Serialize(capture).Should().Be(before);
        CanonicalJson.Serialize(rewritten.Node).Should().Be(CanonicalJson.Serialize(wall)
            .Replace(SampleCapture.TypeId, "new type").Replace(SampleCapture.LevelId, "new level"));
        rewritten.Node.Members["Geometry"].Ref.Should().Be(SampleCapture.GeometryHash);

        rewritten.Node.Members["Location"].Members!.Clear();
        rewritten.Node.Parameters[0].Value!.AsDouble = 0;
        CanonicalJson.Serialize(capture).Should().Be(before, "the copy shares nothing with the source");
    }

    /// <summary>Guards the copy against a slot added to the model later.</summary>
    [Fact]
    public void Every_slot_of_a_value_is_copied()
    {
        var value = new ValueNode
        {
            Kind = "any", AsDouble = 1.5, AsInteger = 2, AsBool = true, AsString = "s", Ref = "r", TypeName = "t",
            Members = [], Items = [], Ordered = true, Entries = [], Reason = "why", Count = 3
        };
        var properties = typeof(ValueNode).GetProperties().Where(p => p.CanWrite).ToList();
        properties.Should().OnlyContain(p => p.GetValue(value) != null, "the value above must set every slot");

        var copy = new RemapTable().Rewrite(WithMember(value)).Node.Members["M"];

        foreach (var property in properties)
            property.GetValue(copy).Should().BeEquivalentTo(property.GetValue(value), property.Name);
    }

    [Fact]
    public void Unresolved_refs_are_reported_with_their_path_wherever_they_are()
    {
        var node = new Node
        {
            Members =
            {
                ["B"] = ValueNode.FromObject("T", new Dictionary<string, ValueNode> { ["Inner"] = ValueNode.FromRef("s2") }),
                ["A"] = ValueNode.FromList([ValueNode.FromRef("known"), ValueNode.FromRef("s1")], ordered: true),
                ["C"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { ["Cut"] = ValueNode.FromRef("s3") }),
                ["D"] = new ValueNode { Kind = ValueKinds.Ref },
                ["E"] = ValueNode.FromObject("Autodesk.Revit.DB.ElementId", new Dictionary<string, ValueNode> { ["Value"] = ValueNode.FromInteger(1234) })
            },
            Parameters = { new ParameterEntry { Kind = ParameterKinds.Project, Key = "P", Value = ValueNode.FromRef("s4") } }
        };

        var rewritten = Table(("known", "target")).Rewrite(node);

        rewritten.Unresolved.Select(u => (u.Path, u.Target)).Should().Equal(
            ("members['A'].items[1]", "s1"),
            ("members['B'].members['Inner']", "s2"),
            ("members['C'].entries['Cut']", "s3"),
            ("members['D']", ""),
            ("members['E']", "1234"),
            ("parameters[0].value", "s4"));
        rewritten.Node.Members["A"].Items!.Select(i => i.Ref).Should().Equal("target", "s1");
    }

    [Theory]
    [InlineData(1234, 1)]
    [InlineData(0, 0)]
    [InlineData(-1, 0)]
    public void A_workset_id_is_reported_when_it_names_a_workset(long workset, int reports)
    {
        var node = WithMember(ValueNode.FromObject("Autodesk.Revit.DB.WorksetId",
            new Dictionary<string, ValueNode> { ["IntegerValue"] = ValueNode.FromInteger(workset) }));
        node.Parameters.Add(new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "ELEM_PARTITION_PARAM", Value = ValueNode.FromInteger(workset) });
        node.Parameters.Add(new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "OTHER", Value = ValueNode.FromInteger(workset) });
        node.Parameters.Add(new ParameterEntry { Kind = ParameterKinds.Project, Key = "ELEM_PARTITION_PARAM", Value = ValueNode.FromInteger(workset) });

        var rewritten = new RemapTable().Rewrite(node);

        rewritten.Unresolved.Should().BeEmpty("a workset must not block composing");
        rewritten.Worksets.Should().HaveCount(2 * reports);
        rewritten.Worksets.Select(u => u.Path).Should().BeSubsetOf(["members['M']", "parameters[0].value"]);
        rewritten.Worksets.Where(u => u.Target != "1234" || !u.Reason.Contains("workset")).Should().BeEmpty();
    }

    [Fact]
    public void A_workset_parameter_without_a_value_is_not_reported()
    {
        var node = new Node();
        node.Parameters.Add(new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "ELEM_PARTITION_PARAM", Value = ValueNode.Null() });
        node.Parameters.Add(new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "ELEM_PARTITION_PARAM" });

        new RemapTable().Rewrite(node).Worksets.Should().BeEmpty();
    }

    [Fact]
    public void A_raw_element_id_is_reported_even_when_it_is_zero()
    {
        var node = WithMember(ValueNode.FromObject("Autodesk.Revit.DB.ElementId",
            new Dictionary<string, ValueNode> { ["Value"] = ValueNode.FromInteger(0) }));

        new RemapTable().Rewrite(node).Unresolved.Should().ContainSingle().Which.Target.Should().Be("0");
    }

    /// <summary>A documented limit: a fresh capture of the target would give the smaller ref the plain key.</summary>
    [Fact]
    public void Repeat_suffixes_of_map_keys_are_kept()
    {
        var node = WithMember(ValueNode.FromMap(new Dictionary<string, ValueNode> { ["k"] = ValueNode.FromRef("a"), ["k#2"] = ValueNode.FromRef("b") }));

        var entries = Table(("a", "z"), ("b", "y")).Rewrite(node).Node.Members["M"].Entries!;

        entries["k"].Ref.Should().Be("z");
        entries["k#2"].Ref.Should().Be("y");
    }

    [Fact]
    public void Built_in_refs_pass_through_unless_the_table_replaces_them()
    {
        const string solid = "BuiltInLinePattern.Solid";
        var node = WithMember(ValueNode.FromRef(solid));

        var untouched = new RemapTable().Rewrite(node);
        untouched.Node.Members["M"].Ref.Should().Be(solid);
        untouched.Unresolved.Should().BeEmpty();

        Table((solid, "t")).Rewrite(node).Node.Members["M"].Ref.Should().Be("t");
    }

    [Fact]
    public void An_unordered_list_is_sorted_again_and_an_ordered_one_is_not()
    {
        var items = new List<ValueNode> { ValueNode.FromRef("a"), ValueNode.FromRef("b"), ValueNode.FromRef("c") };
        var table = Table(("a", "z"), ("b", "y"), ("c", "x"));

        IEnumerable<string?> Rewritten(bool ordered) =>
            table.Rewrite(WithMember(ValueNode.FromList(items, ordered))).Node.Members["M"].Items!.Select(i => i.Ref);

        Rewritten(ordered: false).Should().Equal("x", "y", "z");
        Rewritten(ordered: true).Should().Equal("z", "y", "x");
    }

    /// <summary>How the walker writes a dictionary keyed by ElementId: the ids are refs in pairs, not map keys.</summary>
    [Fact]
    public void A_dictionary_keyed_by_element_id_is_rewritten()
    {
        ValueNode Pair(string key, string value) => ValueNode.FromObject("KeyValuePair", new Dictionary<string, ValueNode>
        {
            ["Key"] = ValueNode.FromRef(key),
            ["Value"] = ValueNode.FromRef(value)
        });
        var node = WithMember(ValueNode.FromList([Pair("a", "c"), Pair("b", "c")], ordered: false));

        var rewritten = Table(("a", "z"), ("b", "y"), ("c", "x")).Rewrite(node);

        rewritten.Unresolved.Should().BeEmpty();
        rewritten.Node.Members["M"].Items!.Select(i => (i.Members!["Key"].Ref, i.Members["Value"].Ref)).Should().Equal(("y", "x"), ("z", "x"));
    }
}
