using System;
using System.Linq;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

/// <summary>
/// The scope manifest loads strictly: a typo or an ambiguous root fails the load instead of
/// silently widening or redirecting a root.
/// </summary>
public class ScopeManifestTests
{
    [Fact]
    public void The_checked_in_manifest_loads()
    {
        var manifest = ScopeManifest.LoadDefault();

        manifest.Roots.Should().NotBeEmpty();
        manifest.Roots.Should().Contain(r => r.Class == "GraphicsStyle" && r.CategoryParent == "OST_Lines");
    }

    /// <summary>The type as well: a stub of it lacks the family name that finds it in another document.</summary>
    [Fact]
    public void Levels_are_captured_in_full_with_their_types_and_a_document_may_have_none()
    {
        var levels = ScopeManifest.LoadDefault().Roots.Where(r => r.Area == "levels").ToList();

        levels.Select(r => r.Class).Should().Equal("Level", "LevelType");
        levels.Should().OnlyContain(r => r.Optional);
    }

    [Fact]
    public void Properties_match_case_insensitively()
    {
        var manifest = ScopeManifest.Parse("""{ "Roots": [ { "CLASS": "Material", "CategoryParent": "OST_Lines" } ] }""");

        manifest.Roots.Should().ContainSingle().Which.CategoryParent.Should().Be("OST_Lines");
    }

    [Theory]
    [InlineData("""{ "roots": [ { "class": "GraphicsStyle", "categoryParnet": "OST_Lines" } ] }""", "categoryParnet")]
    [InlineData("""{ "roots": [], "budjet": { "maxDepth": 3 } }""", "budjet")]
    [InlineData("""{ "roots": [], "budget": { "maxDepht": 3 } }""", "maxDepht")]
    public void An_unknown_property_fails_the_load(string json, string misspelled)
    {
        var act = () => ScopeManifest.Parse(json);

        act.Should().Throw<FormatException>().WithMessage($"*{misspelled}*");
    }

    [Theory]
    [InlineData("""{ "roots": [ { "class": "Material", "category": "OST_Walls" } ] }""", "class, category")]
    [InlineData("""{ "roots": [ { "category": "OST_Walls", "source": "units" } ] }""", "category, source")]
    [InlineData("""{ "roots": [ { "area": "x" } ] }""", "none")]
    public void A_root_must_name_exactly_one_selector(string json, string expected)
    {
        var act = () => ScopeManifest.Parse(json);

        act.Should().Throw<FormatException>().WithMessage($"*roots?0? names*{expected}*exactly one*");
    }

    [Fact]
    public void An_unknown_source_fails_the_load()
    {
        var act = () => ScopeManifest.Parse("""{ "roots": [ { "source": "unit" } ] }""");

        act.Should().Throw<FormatException>().WithMessage("*source 'unit'*");
    }

    [Fact]
    public void CategoryParent_on_a_source_root_fails_the_load()
    {
        var act = () => ScopeManifest.Parse("""{ "roots": [ { "source": "categories", "categoryParent": "OST_Lines" } ] }""");

        act.Should().Throw<FormatException>().WithMessage("*categoryParent on a source root*");
    }

    [Fact]
    public void The_checked_in_manifest_says_what_no_capture_holds()
    {
        var areas = ScopeManifest.LoadDefault().NotCaptured;

        areas.Should().HaveCount(4).And.OnlyContain(a => a.Reason!.EndsWith("."));
        areas.Select(a => a.Area).Should().Equal("family internals", "worksharing state", "linked model contents", "view-specific graphics");
    }

    [Theory]
    [InlineData("""{ "notCaptured": null }""", "notCaptured is null")]
    [InlineData("""{ "notCaptured": [ null ] }""", "notCaptured?0? is null")]
    [InlineData("""{ "notCaptured": [ { "reason": "r" } ] }""", "notCaptured?0? has no area")]
    [InlineData("""{ "notCaptured": [ { "area": " ", "reason": "r" } ] }""", "notCaptured?0? has no area")]
    [InlineData("""{ "notCaptured": [ { "area": "a" } ] }""", "notCaptured?0? has no reason")]
    [InlineData("""{ "notCaptured": [ { "area": "a", "reason": "r" }, { "area": "a", "reason": "s" } ] }""", "notCaptured?1? repeats area 'a'")]
    [InlineData("""{ "notCaptured": [ { "area": "a", "reason": "r", "raeson": "s" } ] }""", "raeson")]
    public void An_area_that_is_not_captured_needs_a_name_of_its_own_and_a_reason(string json, string expected)
    {
        var act = () => ScopeManifest.Parse(json);

        act.Should().Throw<FormatException>().WithMessage($"*{expected}*");
    }

    [Fact]
    public void Geometry_is_on_unless_the_manifest_turns_it_off()
    {
        ScopeManifest.LoadDefault().Geometry.Should().BeTrue();
        ScopeManifest.Parse("""{ "roots": [] }""").Geometry.Should().BeTrue();

        var off = ScopeManifest.Parse("""{ "roots": [], "geometry": false }""");
        off.Geometry.Should().BeFalse();
        off.ComputeHash().Should().NotBe(ScopeManifest.Parse("""{ "roots": [] }""").ComputeHash());
    }

    [Fact]
    public void The_checked_in_manifest_keeps_methods_only_with_a_reason()
    {
        var kept = ScopeManifest.LoadDefault().KeptMethods!;

        kept.Should().OnlyContain(k => k.Reason!.EndsWith("."));
        kept.Select(k => k.Member).Should().Contain(["Element.GetTypeId", "ElementParameterFilter.GetRules", "FilterRule.GetRuleParameter"]);
        ScopeManifest.Parse("""{ "roots": [] }""").KeptMethods.Should().BeNull("then every method is read");
    }

    [Theory]
    [InlineData("""{ "keptMethods": [ null ] }""", "keptMethods?0? is null")]
    [InlineData("""{ "keptMethods": [ { "member": "GetX", "reason": "r" } ] }""", "keptMethods?0? has no member")]
    [InlineData("""{ "keptMethods": [ { "reason": "r" } ] }""", "keptMethods?0? has no member")]
    [InlineData("""{ "keptMethods": [ { "member": "T.GetX" } ] }""", "keptMethods?0? has no reason")]
    [InlineData("""{ "keptMethods": [ { "member": "T.GetX", "reason": "r" }, { "member": "T.GetX", "reason": "s" } ] }""", "keptMethods?1? repeats member 'T.GetX'")]
    public void A_kept_method_needs_a_name_of_its_own_and_a_reason(string json, string expected)
    {
        var act = () => ScopeManifest.Parse(json);

        act.Should().Throw<FormatException>().WithMessage($"*{expected}*");
    }
}
