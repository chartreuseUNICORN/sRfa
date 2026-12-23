using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Identity;

namespace sRvt.Model.Tests.Identity;

/// <summary>Issue 22, step 1: keys, their text form, and the key each captured node gets.</summary>
public class LogicalKeyTests
{
    private const string A = "aaaaaaaa-0000-4000-8000-000000000000-00000001";
    private const string B = "bbbbbbbb-0000-4000-8000-000000000000-00000002";

    public static TheoryData<string> AwkwardNames => new()
    {
        "", " ", "|", "\\", "\\|", "|\\", "\\0", "0", "a|b", "a\\|b", "a:b", "named:x|y", "line\nbreak", "a/b", "Höhe '\" 层"
    };

    [Theory]
    [MemberData(nameof(AwkwardNames))]
    public void Any_name_survives_the_text_form(string name)
    {
        LogicalKey[] keys =
        [
            LogicalKey.Named("C", null, name),
            LogicalKey.Named("C", name, "n", name, null),
            LogicalKey.Type("C", null, name, name),
            LogicalKey.Instance(name, name, "id")
        ];

        foreach (var key in keys)
        {
            var parsed = LogicalKey.Parse(key.ToString());
            parsed.Should().Be(key);
            parsed.Kind.Should().Be(key.Kind);
            parsed.ToString().Should().Be(key.ToString());
        }
    }

    [Fact]
    public void Delimiters_in_names_do_not_make_different_keys_equal()
    {
        LogicalKey[] keys =
        [
            LogicalKey.Named("C", null, "a|b"),
            LogicalKey.Named("C", null, "a", "b"),
            LogicalKey.Named("C", null, "a\\|b"),
            LogicalKey.Named("C", null, "a\\", "b"),
            LogicalKey.Named("C", "", "a"),
            LogicalKey.Named("C", null, "a"),
            LogicalKey.Named("C", "\\0", "a"),
            LogicalKey.Type("C", null, "a", "b")
        ];

        keys.Select(k => k.ToString()).Should().OnlyHaveUniqueItems();
        keys.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void The_text_form_is_pinned()
    {
        LogicalKey.BuiltIn("BuiltInCategory.OST_Walls").ToString().Should().Be("builtIn:BuiltInCategory.OST_Walls");
        LogicalKey.Named("C", null, "a|b", "q").ToString().Should().Be(@"named:C|\0|a\|b|q");
        LogicalKey.Type("C", "K", "F", "T").ToString().Should().Be("type:C|K|F|T");
        LogicalKey.Instance("Doc", "C", A).ToString().Should().Be("instance:Doc|C|" + A);
    }

    [Theory]
    [InlineData("")]
    [InlineData("C|a|b")]
    [InlineData("Named:C|a|b")]
    [InlineData("builtIn:OST_Walls")]
    [InlineData("builtIn:BuiltInCategory.OST_Walls|x")]
    [InlineData("named:C|a")]
    [InlineData("named:|a|b")]
    [InlineData("type:C|a|b")]
    [InlineData(@"type:C|a|\0|b")]
    [InlineData("instance:Doc|C|")]
    [InlineData("instance:Doc|id")]
    [InlineData(@"named:C|\x|b")]
    [InlineData(@"named:C|a|b\")]
    [InlineData(@"named:C|\0a|b")]
    [InlineData(@"named:C|a\0|b")]
    public void Text_that_is_not_a_key_is_rejected(string text)
    {
        FluentActions.Invoking(() => LogicalKey.Parse(text)).Should().Throw<FormatException>();
    }

    [Fact]
    public void Equality_is_ordinal()
    {
        LogicalKey.Named("C", null, "Dash").Should().Be(LogicalKey.Named("C", null, "Dash"));
        LogicalKey.Named("C", null, "Dash").Should().NotBe(LogicalKey.Named("C", null, "dash"));
        LogicalKey.Named("C", null, "\u00e9").Should().NotBe(LogicalKey.Named("C", null, "e\u0301"));
    }

    [Fact]
    public void Every_node_of_a_style_capture_gets_a_meaningful_key()
    {
        var index = new CaptureKeyIndex(StyleCapture.Create("aaaaaaaa", "Source"));
        string Key(int number) => index.KeyOf(StyleCapture.Id("aaaaaaaa", number)).Key.ToString();
        const string db = StyleCapture.Db;

        index.KeyOf(StyleCapture.Lines).Key.Should().Be(LogicalKey.BuiltIn(StyleCapture.Lines));
        index.KeyOf(StyleCapture.Hidden).Key.Should().Be(
            LogicalKey.Named(db + "Category", null, "MEP Hidden", StyleCapture.Lines));
        Key(1).Should().Be($@"named:{db}GraphicsStyle|\0|\0|{StyleCapture.Hidden}|Projection");
        Key(2).Should().Be($@"named:{db}GraphicsStyle|\0|\0|{StyleCapture.Hidden}|Cut", "a stub takes them from its category");
        Key(3).Should().Be($@"named:{db}LinePatternElement|\0|Dash Dot");
        Key(5).Should().Be($"named:{db}ViewPlan|OST_Views|Mechanical|template|FloorPlan");
        Key(6).Should().Be($"named:{db}Level|OST_Levels|Level 1");
        Key(8).Should().Be($@"named:{db}TextNoteType|\0|3/32"" Arial");
        Key(9).Should().Be($@"named:{db}FillPatternElement|\0|Diagonal|Drafting");
        index.Duplicates.Should().BeEmpty();
    }

    [Fact]
    public void A_built_in_needs_no_node()
    {
        var index = new CaptureKeyIndex(new DocumentCapture());

        index.KeyOf("BuiltInLinePattern.Solid").Should().Be(new NodeKeyResult(LogicalKey.BuiltIn("BuiltInLinePattern.Solid"), null));
    }

    [Fact]
    public void A_user_category_is_told_apart_by_its_parent_even_as_a_stub()
    {
        const string doors = "Category:BuiltInCategory.OST_Doors/Frame/Swing";
        const string windows = "Category:BuiltInCategory.OST_Windows/Frame/Swing";
        const string topLevel = "Category:/plan.dwg";
        Node Category(string name) => new() { Class = StyleCapture.Db + "Category", Name = name, Stub = true };
        var index = new CaptureKeyIndex(StyleCapture.With(
            (doors, Category("Frame/Swing")), (windows, Category("Frame/Swing")), (topLevel, Category("plan.dwg"))));

        index.KeyOf(doors).Key.Should().Be(LogicalKey.Named(StyleCapture.Db + "Category", null, "Frame/Swing", "BuiltInCategory.OST_Doors"));
        index.KeyOf(topLevel).Key.Should().Be(LogicalKey.Named(StyleCapture.Db + "Category", null, "plan.dwg", ""));
        index.Duplicates.Should().BeEmpty();
    }

    [Fact]
    public void Structural_and_thermal_assets_of_one_name_differ()
    {
        Node Asset(params string[] parameters)
        {
            var node = StyleCapture.Named("PropertySetElement", "OST_PropertySet", "Steel");
            node.Parameters = parameters.Select(p => new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = p }).ToList();
            return node;
        }

        var index = new CaptureKeyIndex(StyleCapture.With(
            (A, Asset("PHY_MATERIAL_PARAM_YOUNG_MOD1")), (B, Asset("THERMAL_MATERIAL_PARAM_EMISSIVITY")), ("neither", Asset()),
            ("both", Asset("PHY_MATERIAL_PARAM_YOUNG_MOD1", "THERMAL_MATERIAL_PARAM_EMISSIVITY"))));

        index.KeyOf(A).Key.ToString().Should().EndWith("|Steel|structural");
        index.KeyOf(B).Key.ToString().Should().EndWith("|Steel|thermal");
        index.KeyOf("neither").FallbackReason.Should().Contain("structural or thermal");
        index.KeyOf("both").FallbackReason.Should().Contain("structural or thermal");
    }

    [Fact]
    public void Objects_a_document_has_one_of_are_keyed_without_their_localized_name()
    {
        var english = new CaptureKeyIndex(StyleCapture.With((A, StyleCapture.Named("ProjectInfo", "OST_ProjectInformation", "Project Information"))));
        var german = new CaptureKeyIndex(StyleCapture.With((B, StyleCapture.Named("ProjectInfo", "OST_ProjectInformation", "Projektinformationen"))));

        english.KeyOf(A).Should().Be(german.KeyOf(B));
        english.KeyOf(A).FallbackReason.Should().BeNull();
    }

    /// <summary>Spelled out rather than read from the table, so that losing a row fails.</summary>
    [Theory]
    [InlineData("AppearanceAssetElement")]
    [InlineData("GlobalParameter")]
    [InlineData("Level")]
    [InlineData("LinePatternElement")]
    [InlineData("Material")]
    [InlineData("ParameterFilterElement")]
    [InlineData("Phase")]
    [InlineData("ProjectLocation")]
    [InlineData("SelectionFilterElement")]
    [InlineData("TextNoteType")]
    [InlineData("Workset")]
    public void These_classes_are_identified_by_name(string className)
    {
        new CaptureKeyIndex(StyleCapture.With((A, StyleCapture.Named(className, "OST_X", "Existing")))).KeyOf(A)
            .Should().Be(new NodeKeyResult(LogicalKey.Named(StyleCapture.Db + className, "OST_X", "Existing"), null));
    }

    [Fact]
    public void The_two_base_points_are_told_apart_by_category_and_units_and_the_document_need_none()
    {
        var index = new CaptureKeyIndex(StyleCapture.With(
            (A, StyleCapture.Named("BasePoint", "OST_ProjectBasePoint", "")),
            (B, StyleCapture.Named("BasePoint", "OST_SharedBasePoint", "")),
            ("Document", StyleCapture.Named("Document", null, "Tower")),
            ("Document:Units", StyleCapture.Named("Units", null, "Units"))));

        index.KeyOf(A).Should().Be(new NodeKeyResult(LogicalKey.Named(StyleCapture.Db + "BasePoint", "OST_ProjectBasePoint", null), null));
        index.KeyOf(B).Should().Be(new NodeKeyResult(LogicalKey.Named(StyleCapture.Db + "BasePoint", "OST_SharedBasePoint", null), null));
        index.KeyOf("Document").Should().Be(new NodeKeyResult(LogicalKey.Named(StyleCapture.Db + "Document", null, null), null), "two states of a project can have two file names");
        index.KeyOf("Document:Units").Should().Be(new NodeKeyResult(LogicalKey.Named(StyleCapture.Db + "Units", null, null), null));
    }

    public static TheoryData<Node> DoorFamilies()
    {
        var byFamilyCategory = StyleCapture.Named("Family", null, "Round");
        byFamilyCategory.Members["FamilyCategory"] = ValueNode.FromRef("BuiltInCategory.OST_Doors");
        var byCategoryMember = StyleCapture.Named("Family", null, "Round");
        byCategoryMember.Members["FamilyCategory"] = ValueNode.Null();
        byCategoryMember.Members["Category"] = ValueNode.FromRef("BuiltInCategory.OST_Doors");
        return new TheoryData<Node> { byFamilyCategory, byCategoryMember, StyleCapture.Named("Family", "OST_Doors", "Round") };
    }

    [Theory]
    [MemberData(nameof(DoorFamilies))]
    public void A_family_is_qualified_by_its_category_wherever_the_capture_holds_it(Node family)
    {
        new CaptureKeyIndex(StyleCapture.With((A, family))).KeyOf(A).Key.ToString()
            .Should().EndWith("|Round|BuiltInCategory.OST_Doors");
    }

    [Fact]
    public void Types_of_one_family_and_name_differ_by_category()
    {
        Node Symbol(string category)
        {
            var node = StyleCapture.Named("FamilySymbol", category, "Standard");
            node.Members["FamilyName"] = ValueNode.FromString("Round");
            return node;
        }

        var index = new CaptureKeyIndex(StyleCapture.With((A, Symbol("OST_Doors")), (B, Symbol("OST_Windows"))));

        index.KeyOf(A).Key.Should().Be(LogicalKey.Type(StyleCapture.Db + "FamilySymbol", "OST_Doors", "Round", "Standard"));
        index.Duplicates.Should().BeEmpty();
    }

    public static TheoryData<string, Node?> NodesWithoutEnoughData()
    {
        const string db = StyleCapture.Db;
        Node Stub(string className) => new() { Class = db + className, Name = "x", Stub = true };
        Node Walked(string className, params (string, ValueNode)[] members) =>
            new() { Class = db + className, Name = "x", Members = members.ToDictionary(m => m.Item1, m => m.Item2) };

        return new TheoryData<string, Node?>
        {
            { "node is null", null },
            { "no class", new Node { Name = "x" } },
            { "no name", StyleCapture.Named("Material", "OST_Materials", null) },
            { "stub of class", Stub("ElementType") },
            { "Target", Stub("FillPatternElement") },
            { "which category it belongs to", Stub("GraphicsStyle") },
            { "family's category", Stub("Family") },
            { "type's category", Walked("FamilySymbol", ("FamilyName", ValueNode.FromString("Round"))) },
            { "does not give its parent", Stub("Category") },
            { "not identified by name", Walked("Wall") },
            { "no family name", Walked("SiteLocation", ("FamilyName", ValueNode.FromString(""))) },
            { "not a template", Walked("ViewPlan", ("IsTemplate", ValueNode.FromBool(false))) },
            { "ViewType", Walked("ViewPlan", ("IsTemplate", ValueNode.FromBool(true))) }
        };
    }

    [Theory]
    [MemberData(nameof(NodesWithoutEnoughData))]
    public void A_node_without_enough_data_falls_back_and_says_why(string reason, Node? node)
    {
        var result = new CaptureKeyIndex(StyleCapture.With((A, node!))).KeyOf(A);

        result.Key.Should().Be(LogicalKey.Instance("Source", node?.Class, A));
        result.FallbackReason.Should().Contain(reason);
    }

    [Fact]
    public void A_style_two_categories_claim_falls_back()
    {
        Node Category(string name) => new()
        {
            Class = StyleCapture.Db + "Category",
            Name = name,
            Members = { ["GetGraphicsStyle"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { ["Cut"] = ValueNode.FromRef(A) }) }
        };
        var index = new CaptureKeyIndex(StyleCapture.With(
            (A, new Node { Class = StyleCapture.Db + "GraphicsStyle", Stub = true }),
            ("BuiltInCategory.OST_Doors", Category("Doors")), ("BuiltInCategory.OST_Walls", Category("Walls"))));

        index.KeyOf(A).FallbackReason.Should().Contain("exactly one category");
    }

    [Fact]
    public void A_key_that_names_no_node_falls_back()
    {
        new CaptureKeyIndex(new DocumentCapture { Source = "Source" }).KeyOf(A).Should().Be(
            new NodeKeyResult(LogicalKey.Instance("Source", null, A), "the capture has no such node"));
    }

    [Fact]
    public void Duplicates_are_reported_in_the_same_order_however_the_capture_was_filled()
    {
        (string, Node)[] nodes =
        [
            ("m2", StyleCapture.Named("Material", null, "Steel")),
            ("p3", StyleCapture.Named("LinePatternElement", null, "Dash")),
            ("p1", StyleCapture.Named("LinePatternElement", null, "Dash")),
            ("other case", StyleCapture.Named("LinePatternElement", null, "DASH")),
            ("m1", StyleCapture.Named("Material", null, "Steel")),
            ("p2", StyleCapture.Named("LinePatternElement", null, "Dash"))
        ];

        foreach (var order in new[] { nodes, nodes.Reverse().ToArray() })
        {
            var duplicates = new CaptureKeyIndex(StyleCapture.With(order)).Duplicates;

            duplicates.Select(d => d.Key.ToString()).Should().Equal(
                $@"named:{StyleCapture.Db}LinePatternElement|\0|Dash", $@"named:{StyleCapture.Db}Material|\0|Steel");
            duplicates[0].NodeKeys.Should().Equal("p1", "p2", "p3");
            duplicates[1].NodeKeys.Should().Equal("m1", "m2");
        }
    }
}
