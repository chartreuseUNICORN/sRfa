using System.Collections.Generic;
using System.Linq;
using sRvt.Identity;

namespace sRvt.Model.Tests.Identity;

/// <summary>Redaction gives every name it removes the same mark, so the mark must never identify anything.</summary>
public class RedactedNameTests
{
    private const string Import = "Category:/Contoso.dwg";
    private const string OtherImport = "Category:/Fabrikam.dwg";

    private static CaptureKeyIndex Index(params (string Key, Node Node)[] nodes) => new(Redacted(nodes));

    private static DocumentCapture Redacted(params (string Key, Node Node)[] nodes) =>
        CaptureRedactor.Redact(StyleCapture.With(nodes));

    private static Node Category(string name) => new() { Class = StyleCapture.Db + "Category", Name = name, Stub = true };

    private static Resolution Resolve(CaptureKeyIndex source, CaptureKeyIndex target, string key) =>
        new KeyResolver(source, target).Resolve(key);

    [Fact]
    public void Two_places_whose_names_were_removed_do_not_match()
    {
        var paris = Index(("s", StyleCapture.Named("ProjectLocation", null, "Paris")));
        var oslo = Index(("t", StyleCapture.Named("ProjectLocation", null, "Oslo")));

        var resolution = Resolve(paris, oslo, "s");

        resolution.Outcome.Should().Be(ResolutionOutcome.Ambiguous);
        resolution.TargetId.Should().BeNull();
        resolution.Candidates.Should().Equal("t");
        resolution.Reason.Should().Contain("its name was redacted");
        paris.KeyOf("s").FallbackReason.Should().Be("its name was redacted");
    }

    /// <summary>A sweep removes the name of any object that repeats a removed value.</summary>
    [Theory]
    [InlineData("Material")]
    [InlineData("WallType")]
    public void Nor_do_two_objects_of_another_class(string type)
    {
        static (string, Node) Client(string name) => ("info", new Node
        {
            Class = StyleCapture.Db + "ProjectInfo", Members = { ["ClientName"] = ValueNode.FromString(name) }
        });
        Node Named(string name) => new()
        {
            Class = StyleCapture.Db + type, Name = name, Members = { ["FamilyName"] = ValueNode.FromString("Basic") }
        };
        var source = Index(Client("Contoso"), ("s", Named("Contoso")));
        var target = Index(Client("Fabrikam"), ("t", Named("Fabrikam")));

        var resolution = Resolve(source, target, "s");

        resolution.Outcome.Should().NotBe(ResolutionOutcome.Matched);
        resolution.Reason.Should().Contain("its name was redacted");
        Resolve(source, target, "info").Outcome.Should().Be(ResolutionOutcome.Matched, "a document has one, so its name does not matter");
    }

    [Fact]
    public void Two_drawings_do_not_match_nor_their_layers_and_styles()
    {
        (string, Node)[] Drawing(string key, string file) =>
        [
            (key, Category(file)),
            ("Category:" + key + "/A-WALL", Category("A-WALL")),
            ("style", new Node
            {
                Class = StyleCapture.Db + "GraphicsStyle", Name = "A-WALL",
                Members =
                {
                    ["GraphicsStyleCategory"] = ValueNode.FromRef("Category:" + key + "/A-WALL"),
                    ["GraphicsStyleType"] = ValueNode.FromEnum(StyleCapture.Db + "GraphicsStyleType", "Projection")
                }
            })
        ];
        var source = Index(Drawing(Import, "Contoso.dwg"));
        var target = Index(Drawing(OtherImport, "Fabrikam.dwg"));

        foreach (var key in new[] { "Category:/redacted", "Category:Category:/redacted/A-WALL", "style" })
        {
            target.Contains(key).Should().BeTrue();
            var resolution = Resolve(source, target, key);
            resolution.Outcome.Should().NotBe(ResolutionOutcome.Matched, key);
            resolution.Reason.Should().Contain("redacted");
        }
    }

    private static RemapTable Earlier(string source, string target)
    {
        var table = new RemapTable();
        table.Add(source, target);
        return table;
    }

    /// <summary>The marks are numbered in the order of the names, so in the next file one can be another drawing.</summary>
    [Fact]
    public void An_earlier_entry_is_not_used_for_a_key_that_lost_a_name()
    {
        var source = Index((Import, Category("Contoso.dwg")), ("Category:" + Import + "/L1", Category("L1")));
        var target = new CaptureKeyIndex(StyleCapture.With(("t", Category("Elsewhere"))));
        foreach (var key in new[] { "Category:/redacted", "Category:Category:/redacted/L1" })
        {
            var resolver = new KeyResolver(source, target, earlier: Earlier(key, "t"));

            var resolution = resolver.Resolve(key);

            resolution.Outcome.Should().Be(ResolutionOutcome.None, key);
            resolution.Reason.Should().Contain("earlier table was not used").And.Contain("was redacted");
            resolver.IsStable(key, "t").Should().BeFalse();
            new KeyResolver(source, target, new Dictionary<string, string> { [key] = "t" }, Earlier(key, "t")).Resolve(key)
                .MatchedBy.Should().Be(MatchedBy.CallerMapping);
        }
    }

    [Fact]
    public void Nor_for_a_name_that_lost_a_file_name_in_its_middle()
    {
        const string key = "Category:BuiltInCategory.OST_Lines/redacted lines";
        var source = Index(
            ("link", new Node { Class = StyleCapture.Db + "CADLinkType", Name = "Contoso.dwg" }),
            ("Category:BuiltInCategory.OST_Lines/Contoso.dwg lines", Category("Contoso.dwg lines")));
        source.Contains(key).Should().BeTrue();

        new KeyResolver(source, Index(("t", Category("x"))), earlier: Earlier(key, "t")).Resolve(key)
            .Outcome.Should().NotBe(ResolutionOutcome.Matched);
    }

    [Fact]
    public void Nor_when_it_is_the_target_that_lost_the_name()
    {
        var source = new CaptureKeyIndex(StyleCapture.With(("s", StyleCapture.Named("Material", null, "Steel"))));

        var resolution = new KeyResolver(source, Index((Import, Category("Contoso.dwg"))), earlier: Earlier("s", "Category:/redacted")).Resolve("s");

        resolution.Outcome.Should().Be(ResolutionOutcome.None);
        resolution.Reason.Should().Contain("earlier table was not used");
    }

    [Fact]
    public void An_earlier_entry_for_a_UniqueId_is_still_used()
    {
        var source = Index(("s", StyleCapture.Named("ProjectLocation", null, "Paris")));

        new KeyResolver(source, Index(("t", StyleCapture.Named("ProjectLocation", null, "Oslo"))), earlier: Earlier("s", "t")).Resolve("s")
            .MatchedBy.Should().Be(MatchedBy.EarlierRemap, "the key of an element does not come from its name");
    }

    [Fact]
    public void A_full_source_hears_that_the_target_lost_names()
    {
        var source = new CaptureKeyIndex(StyleCapture.With(("s", StyleCapture.Named("ProjectLocation", null, "Paris"))));

        Resolve(source, Index(("t", StyleCapture.Named("ProjectLocation", null, "Paris"))), "s").Reason
            .Should().Contain("1 of the same class lost a name to redaction");
        Resolve(source, Index(("t", StyleCapture.Named("Material", null, "Steel"))), "s").Reason.Should().NotContain("redaction");
    }

    /// <summary>Files made from one template share UniqueIds, and only their titles told them apart.</summary>
    [Fact]
    public void Two_documents_whose_titles_were_removed_are_not_the_same_document()
    {
        CaptureKeyIndex Model(string title)
        {
            var capture = StyleCapture.With(("wall", StyleCapture.Named("Wall", null, "Generic")));
            capture.Source = title;
            return new CaptureKeyIndex(CaptureRedactor.Redact(capture));
        }

        Resolve(Model("Contoso"), Model("Fabrikam"), "wall").Outcome.Should().Be(ResolutionOutcome.None);
    }

    [Fact]
    public void A_family_whose_name_was_removed_says_so()
    {
        var type = new Node
        {
            Class = StyleCapture.Db + "WallType", Name = "Generic", Members = { ["FamilyName"] = ValueNode.Denied("redacted") }
        };

        Index(("t", type)).KeyOf("t").FallbackReason.Should().Be("the name of its family was redacted");
    }

    /// <summary>The word alone proves nothing: only the entry in the warnings makes it a mark.</summary>
    [Fact]
    public void An_object_that_is_really_called_redacted_still_matches()
    {
        static CaptureKeyIndex Real(string key) =>
            new(StyleCapture.With((key, StyleCapture.Named("Material", null, "redacted")), ("Category:BuiltInCategory.OST_Lines/redacted", Category("redacted"))));

        Resolve(Real("s"), Real("t"), "s").TargetId.Should().Be("t");
        Resolve(Real("s"), Real("t"), "Category:BuiltInCategory.OST_Lines/redacted").Outcome.Should().Be(ResolutionOutcome.Matched);
        Resolve(Index(("s", StyleCapture.Named("Material", null, "Steel"))), Index(("t", StyleCapture.Named("Material", null, "Steel"))), "s")
            .TargetId.Should().Be("t", "a name that is still there identifies");
    }

    [Fact]
    public void A_view_that_is_not_a_template_is_still_nobodys_rival()
    {
        var view = new Node
        {
            Class = StyleCapture.Db + "View3D", Name = "{3D - ada}", Members = { ["IsTemplate"] = ValueNode.FromBool(false) }
        };

        Index(("v", view)).KeyOf("v").FallbackReason.Should().Be("the view is not a template");
        view.Members["IsTemplate"] = ValueNode.FromBool(true);
        Index(("v", view)).KeyOf("v").FallbackReason.Should().Be("its name was redacted");
    }
}
