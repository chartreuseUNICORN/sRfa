using System;
using System.Collections.Generic;

namespace sRvt.Reflection.Tests;

/// <summary>The type table of a capture, built from stub types on both runtimes.</summary>
public class TypeTableTests
{
    public class Element;
    public class ElementType : Element;
    public class WallType : ElementType;
    public struct Point;
    public class Holder<T>;
    public class Held : Holder<Element>;
    public enum Kind { Basic, Curtain = 7, AlsoBasic = 0 }
    [Flags] public enum Sides { None = 0, A = 1, B = 2, C = 4 }
    public enum Small : short { Low = -3 }
    public enum Big : long { Far = -5000000000 }
    public enum TooBig : ulong { Top = ulong.MaxValue }
    public enum Categories { OST_Walls = -2000011 }
    public enum ParameterNames { WIDTH = -1001000 }

    private static Type? Resolve(string name) => name switch
    {
        TypeUses.BuiltInCategory => typeof(Categories),
        TypeUses.BuiltInParameter => typeof(ParameterNames),
        "throws" => throw new System.IO.FileLoadException(),
        _ => typeof(TypeTableTests).GetNestedType(name)
    };

    private static (Dictionary<string, TypeDef> Table, List<string> Warnings) Build(Node node)
    {
        var warnings = new List<string>();
        return (TypeTable.Build(new DocumentCapture { Nodes = { ["n"] = node } }, Resolve, warnings), warnings);
    }

    private static Node With(params ValueNode[] values) => new() { Members = { ["M"] = ValueNode.FromList([.. values], ordered: true) } };

    private static string Full(string name) => "sRvt.Reflection.Tests.TypeTableTests+" + name;

    [Fact]
    public void A_class_is_there_with_its_bases_up_to_but_not_including_object()
    {
        var (table, warnings) = Build(new Node { Class = "WallType" });

        table.Should().BeEquivalentTo(new Dictionary<string, TypeDef>
        {
            ["WallType"] = new() { Base = Full("ElementType") },
            [Full("ElementType")] = new() { Base = Full("Element") },
            [Full("Element")] = new()
        });
        warnings.Should().BeEmpty();
    }

    /// <summary>A generic base is named as the walker names it, without assembly versions that differ by runtime.</summary>
    [Fact]
    public void A_value_type_and_a_generic_base_are_the_same_on_both_runtimes()
    {
        var (table, _) = Build(With(ValueNode.FromObject("Point", []), ValueNode.FromObject("Held", [])));

        table["Point"].Base.Should().Be("System.ValueType");
        table.Should().ContainKey("System.ValueType");
        table["Held"].Base.Should().NotContain("Version=");
        table.Should().ContainKey(table["Held"].Base!);
    }

    [Fact]
    public void Enum_names_get_their_numbers_and_only_names_in_use_are_there()
    {
        var (table, warnings) = Build(With(
            ValueNode.FromEnum("Kind", "Curtain"), ValueNode.FromEnum("Kind", "AlsoBasic"), ValueNode.FromEnum("Kind", "42"),
            ValueNode.FromEnum("Sides", "A, C"), ValueNode.FromEnum("Small", "Low"), ValueNode.FromEnum("Big", "Far")));

        table["Kind"].Values.Should().BeEquivalentTo(new Dictionary<string, long> { ["Curtain"] = 7, ["AlsoBasic"] = 0, ["42"] = 42 });
        table["Kind"].Base.Should().BeNull();
        table["Sides"].Values.Should().BeEquivalentTo(new Dictionary<string, long> { ["A, C"] = 5 });
        table["Small"].Values!["Low"].Should().Be(-3);
        table["Big"].Values!["Far"].Should().Be(-5000000000);
        warnings.Should().BeEmpty();
    }

    [Fact]
    public void Categories_references_and_parameter_keys_get_numbers_without_the_repeat_suffix()
    {
        var (table, warnings) = Build(new Node
        {
            Class = "Element", Category = "OST_Walls",
            Parameters = { new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "WIDTH#2", Value = ValueNode.Null() } }
        });

        table[TypeUses.BuiltInCategory].Values.Should().BeEquivalentTo(new Dictionary<string, long> { ["OST_Walls"] = -2000011 });
        table[TypeUses.BuiltInParameter].Values.Should().BeEquivalentTo(new Dictionary<string, long> { ["WIDTH"] = -1001000 });
        warnings.Should().BeEmpty();
    }

    [Fact]
    public void What_cannot_be_looked_up_is_left_out_with_one_warning_that_names_nothing()
    {
        var node = With(ValueNode.FromObject("Secret", []), ValueNode.FromObject("throws", []), ValueNode.FromEnum("Kind", "Secret"),
            ValueNode.FromEnum("TooBig", "Top"), ValueNode.FromEnum("Element", "NotAnEnum"), ValueNode.FromEnum("Small", "Low"));
        node.Class = "Element";
        node.Category = "OST_Secret";

        var (table, warnings) = Build(node);

        // Without one of its names in use, an enum would not validate, so it is left out whole.
        table.Keys.Should().BeEquivalentTo("Element", "Small", TypeUses.BuiltInCategory);
        table[TypeUses.BuiltInCategory].Values.Should().BeEmpty();
        warnings.Should().Equal("types: 6 names could not be looked up and are not in the type table.");
        DocumentCaptureValidator.Validate(new DocumentCapture { Types = table }).Should().BeEmpty();
    }
}
