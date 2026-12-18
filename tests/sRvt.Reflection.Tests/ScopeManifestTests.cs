using System;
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
    public void Geometry_is_on_unless_the_manifest_turns_it_off()
    {
        ScopeManifest.LoadDefault().Geometry.Should().BeTrue();
        ScopeManifest.Parse("""{ "roots": [] }""").Geometry.Should().BeTrue();

        var off = ScopeManifest.Parse("""{ "roots": [], "geometry": false }""");
        off.Geometry.Should().BeFalse();
        off.ComputeHash().Should().NotBe(ScopeManifest.Parse("""{ "roots": [] }""").ComputeHash());
    }
}
