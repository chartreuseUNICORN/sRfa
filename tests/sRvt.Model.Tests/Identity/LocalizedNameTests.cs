using System.Collections.Generic;
using System.Linq;
using sRvt.Identity;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Identity;

/// <summary>Issue 17, step 4: the language Revit runs in does not change the key of built-in content.</summary>
public class LocalizedNameTests
{
    private const string Doors = "BuiltInCategory.OST_Doors";
    private const string Glass = "BuiltInCategory.OST_DoorsGlassProjection";
    private const string UserGlass = "Category:BuiltInCategory.OST_Doors/Glass";

    /// <summary>The names here that Revit translates. User content in the fixture never uses one.</summary>
    private static readonly Dictionary<string, string> German = new()
    {
        ["Lines"] = "Linien",
        ["Doors"] = "Türen",
        ["Glass"] = "Glas",
        ["<Solid fill>"] = "<Flächenfüllung>",
        ["Text"] = "Textfamilie",
        ["Level"] = "Ebene",
        ["Project Information"] = "Projektinformationen"
    };

    private static Node Solid(string name, bool isSolid = true) => StyleCapture.FillPattern(name, "Drafting", isSolid);

    private static Node TypeOf(string className, string? category, string family, string name)
    {
        var node = StyleCapture.Named(className, category, name);
        node.Members["FamilyName"] = ValueNode.FromString(family);
        return node;
    }

    private static Node Category(string? builtIn, string name, string? projectionStyle = null)
    {
        var node = StyleCapture.Named("Category", builtIn, name);
        if (projectionStyle is not null)
            node.Members["GetGraphicsStyle"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { ["Projection"] = ValueNode.FromRef(projectionStyle) });
        return node;
    }

    private static Node Style(string category, string name)
    {
        var node = StyleCapture.Named("GraphicsStyle", null, name);
        node.Members["GraphicsStyleCategory"] = ValueNode.FromRef(category);
        node.Members["GraphicsStyleType"] = ValueNode.FromEnum(StyleCapture.Db + "GraphicsStyleType", "Projection");
        return node;
    }

    private static DocumentCapture English()
    {
        var capture = StyleCapture.Create("aaaaaaaa", "Source");
        capture.Nodes[Doors] = Category("OST_Doors", "Doors");
        capture.Nodes[Glass] = Category("OST_DoorsGlassProjection", "Glass", "glass stub");
        capture.Nodes["doors style"] = Style(Doors, "Doors");
        capture.Nodes["glass stub"] = new Node { Class = StyleCapture.Db + "GraphicsStyle", Name = "Glass", Stub = true };
        capture.Nodes["solid"] = Solid("<Solid fill>");
        capture.Nodes["level type"] = TypeOf("LevelType", "OST_Levels", "Level", "Head");
        capture.Nodes["info"] = StyleCapture.Named("ProjectInfo", "OST_ProjectInformation", "Project Information");
        return capture;
    }

    private static DocumentCapture Translated(DocumentCapture capture)
    {
        var copy = DocumentCaptureFile.Parse(CanonicalJson.Serialize(capture));
        var used = new HashSet<string>();
        string Translate(string text)
        {
            if (!German.TryGetValue(text, out var german)) return text;
            used.Add(text);
            return german;
        }

        foreach (var node in copy.Nodes.Values)
        {
            if (node.Name is not null) node.Name = Translate(node.Name);
            if (node.Members.TryGetValue("FamilyName", out var family)) family.AsString = Translate(family.AsString!);
        }

        used.Should().BeEquivalentTo(German.Keys, "each translation must be exercised");
        return copy;
    }

    [Fact]
    public void Renaming_all_built_in_content_changes_no_key()
    {
        var capture = English();
        var english = new CaptureKeyIndex(capture);
        var german = new CaptureKeyIndex(Translated(capture));

        foreach (var key in capture.Nodes.Keys)
        {
            german.KeyOf(key).Should().Be(english.KeyOf(key), key);
            english.KeyOf(key).FallbackReason.Should().BeNull(key);
        }

        english.Duplicates.Should().BeEmpty();
    }

    [Fact]
    public void The_keys_of_built_in_content_are_pinned()
    {
        var index = new CaptureKeyIndex(English());
        const string db = StyleCapture.Db;

        index.KeyOf("solid").Key.ToString().Should().Be($@"named:{db}FillPatternElement|\0|\0|Drafting|solid");
        index.KeyOf("level type").Key.ToString().Should().Be($"named:{db}LevelType|OST_Levels|Head|BuiltInCategory.OST_Levels");
        index.KeyOf(Glass).Key.ToString().Should().Be("builtIn:" + Glass);
        index.KeyOf("glass stub").Key.ToString().Should().Be($@"named:{db}GraphicsStyle|\0|\0|{Glass}|Projection");
    }

    [Fact]
    public void User_content_with_a_built_in_name_has_another_key()
    {
        var index = new CaptureKeyIndex(StyleCapture.With(
            (Glass, Category("OST_DoorsGlassProjection", "Glass")), (UserGlass, Category(null, "Glass")),
            ("built-in style", Style(Glass, "Glass")), ("user style", Style(UserGlass, "Glass")),
            ("solid", Solid("<Solid fill>")), ("hatch", Solid("<Solid fill>", isSolid: false)), ("solid by name", Solid("solid", isSolid: false)),
            ("line pattern", StyleCapture.Named("LinePatternElement", null, "Solid"))));

        index.Duplicates.Should().BeEmpty();
        index.KeyOf("line pattern").Key.Should().NotBe(index.KeyOf("BuiltInLinePattern.Solid").Key);
        index.KeyOf("hatch").Key.Should().Be(LogicalKey.Named(StyleCapture.Db + "FillPatternElement", null, "<Solid fill>", "Drafting"));
    }

    [Fact]
    public void The_solid_fill_resolves_across_languages_and_past_a_hatch_with_its_name()
    {
        var source = new CaptureKeyIndex(StyleCapture.With(("s", Solid("<Solid fill>"))));
        var target = new CaptureKeyIndex(StyleCapture.With(
            ("hatch", Solid("<Solid fill>", isSolid: false)), ("t", Solid("<Flächenfüllung>"))));

        new KeyResolver(source, target).Resolve("s").TargetId.Should().Be("t");
    }

    [Fact]
    public void Two_solid_fills_are_a_choice_for_the_caller()
    {
        var source = new CaptureKeyIndex(StyleCapture.With(("s", Solid("<Solid fill>"))));
        var target = new CaptureKeyIndex(StyleCapture.With(("a", Solid("<Solid fill>")), ("b", Solid("Mine"))));

        var result = new KeyResolver(source, target).Resolve("s");

        result.Outcome.Should().Be(ResolutionOutcome.Ambiguous);
        result.Candidates.Should().Equal("a", "b");
    }

    /// <summary>Matched silently, "Mine" would become the target's built-in pattern because nothing tells the two apart.</summary>
    [Fact]
    public void Source_objects_sharing_a_built_in_key_are_each_a_choice_for_the_caller()
    {
        var source = new CaptureKeyIndex(StyleCapture.With(("s", Solid("<Solid fill>")), ("mine", Solid("Mine"))));
        var target = new CaptureKeyIndex(StyleCapture.With(("t", Solid("<Solid fill>"))));
        var resolver = new KeyResolver(source, target);

        foreach (var key in new[] { "s", "mine" })
        {
            var result = resolver.Resolve(key);
            result.Outcome.Should().Be(ResolutionOutcome.Ambiguous);
            result.TargetId.Should().BeNull();
            result.Candidates.Should().Equal("t");
            result.Reason.Should().Contain("1 other source objects have the same key").And.Contain("leaves out the name");
        }

        new KeyResolver(source, target, new Dictionary<string, string> { ["mine"] = "t" }).Resolve("mine").TargetId.Should().Be("t");
        new KeyResolver(source, new CaptureKeyIndex(new DocumentCapture())).Resolve("mine").Outcome.Should().Be(ResolutionOutcome.None);
    }

    [Fact]
    public void One_solid_fill_matches_the_only_other_whatever_they_are_called()
    {
        var source = new CaptureKeyIndex(StyleCapture.With(("s", Solid("Mine"))));
        var target = new CaptureKeyIndex(StyleCapture.With(("t", Solid("<Solid fill>"))));

        new KeyResolver(source, target).Resolve("s").TargetId.Should().Be("t");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_pattern_that_may_be_solid_is_never_matched_silently(bool denied)
    {
        Node Unknown()
        {
            var node = Solid("X");
            var pattern = node.Members["GetFillPattern"].Members!;
            pattern.Remove("IsSolidFill");
            if (denied) pattern["IsSolidFill"] = ValueNode.Denied(ValueReasons.Disabled);
            return node;
        }

        var unknown = new CaptureKeyIndex(StyleCapture.With(("u", Unknown())));
        unknown.KeyOf("u").FallbackReason.Should().Contain("IsSolidFill");

        foreach (var isSolid in new[] { true, false })
        {
            var known = StyleCapture.With(("k", Solid("X", isSolid)));
            known.Source = "Other";
            new KeyResolver(unknown, new CaptureKeyIndex(known)).Resolve("u").Outcome.Should().Be(ResolutionOutcome.Ambiguous);
            new KeyResolver(new CaptureKeyIndex(known), unknown).Resolve("k").Outcome.Should().Be(ResolutionOutcome.Ambiguous);
        }
    }

    [Fact]
    public void A_level_type_stub_without_a_category_is_ambiguous_beside_the_full_type()
    {
        var stub = StyleCapture.Named("LevelType", null, "Head");
        stub.Stub = true;
        var source = new CaptureKeyIndex(StyleCapture.With(("s", stub)));
        var target = new CaptureKeyIndex(StyleCapture.With(("t", TypeOf("LevelType", "OST_Levels", "Level", "Head"))));

        new KeyResolver(source, target).Resolve("s").Candidates.Should().Equal("t");
        new KeyResolver(target, source).Resolve("t").Candidates.Should().Equal("s");
    }

    [Fact]
    public void Other_types_keep_their_family_name()
    {
        var index = new CaptureKeyIndex(StyleCapture.With(
            ("basic", TypeOf("WallType", "OST_Walls", "Basic Wall", "Standard")),
            ("curtain", TypeOf("WallType", "OST_Walls", "Curtain Wall", "Standard"))));

        index.Duplicates.Should().BeEmpty();
    }
}
