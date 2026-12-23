using System;
using System.Linq;
using sRvt.Capture.Project;
using sRvt.Serialization;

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

        areas.Should().OnlyContain(a => a.Reason!.EndsWith(".") && a.Members == null);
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
        ScopeManifest.LoadDefault().Geometry.Should().Be(GeometryLevel.Full);
        ScopeManifest.Parse("""{ "roots": [] }""").Geometry.Should().Be(GeometryLevel.Full);

        var off = ScopeManifest.Parse("""{ "roots": [], "geometry": false }""");
        off.Geometry.Should().Be(GeometryLevel.None);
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

    [Theory]
    [InlineData("""{ "capturedElsewhere": [ null ] }""", "capturedElsewhere?0? is null")]
    [InlineData("""{ "capturedElsewhere": [ { "member": "GetX", "reason": "r" } ] }""", "capturedElsewhere?0? has no member")]
    [InlineData("""{ "capturedElsewhere": [ { "reason": "r" } ] }""", "capturedElsewhere?0? has no member")]
    [InlineData("""{ "capturedElsewhere": [ { "member": "T.GetX" } ] }""", "capturedElsewhere?0? has no reason")]
    [InlineData("""{ "capturedElsewhere": [ { "member": "T.GetX", "reason": "r" }, { "member": "T.GetX", "reason": "s" } ] }""", "capturedElsewhere?1? repeats member 'T.GetX'")]
    [InlineData("""{ "capturedElsewhere": [ { "member": "T.GetX", "reason": "r", "withGeometry": true } ] }""", "withGeometry")]
    public void A_member_captured_elsewhere_needs_a_name_of_its_own_and_a_reason(string json, string expected)
    {
        var act = () => ScopeManifest.Parse(json);

        act.Should().Throw<FormatException>().WithMessage($"*{expected}*");
    }

    [Fact]
    public void Only_the_checked_in_manifests_name_what_is_captured_elsewhere()
    {
        var normal = ScopeManifest.LoadDefault().CapturedElsewhere!;

        normal.Should().OnlyContain(c => c.Reason!.EndsWith("."));
        normal.Where(c => c.OnlyWithGeometry).Select(c => c.Member).Should().Equal("Element.Geometry");
        var wide = ScopeManifest.LoadWide().CapturedElsewhere!;
        wide.Take(normal.Count).Should().BeEquivalentTo(normal, o => o.WithStrictOrdering());
        wide.Skip(normal.Count).Should().OnlyContain(c => c.Reason!.EndsWith("."));
        wide.Skip(normal.Count).Where(c => c.Reason!.Contains(sRvt.Reflection.Walker.ObjectWalker.ItemsMember)).Should().HaveCount(3);

        var other = ScopeManifest.Parse("""{ "roots": [] }""");
        other.CapturedElsewhere.Should().BeNull();
        CanonicalJson.Serialize(other).Should().NotContain("capturedElsewhere", "its hash is in files that exist");
    }

    [Theory]
    [InlineData("true", GeometryLevel.Full)]
    [InlineData("\"full\"", GeometryLevel.Full)]
    [InlineData("\"summary\"", GeometryLevel.Summary)]
    [InlineData("\"none\"", GeometryLevel.None)]
    [InlineData("false", GeometryLevel.None)]
    public void Geometry_has_three_levels_and_still_reads_true_and_false(string json, object level)
    {
        var manifest = ScopeManifest.Parse("{ \"geometry\": " + json + " }");

        manifest.Geometry.Should().Be((GeometryLevel)level);
        ScopeManifest.Parse(sRvt.Serialization.CanonicalJson.Serialize(manifest)).Geometry.Should().Be((GeometryLevel)level);
    }

    [Theory]
    [InlineData("\"fine\"")]
    [InlineData("1")]
    [InlineData("null")]
    public void Another_geometry_level_fails_the_load(string json)
    {
        var act = () => ScopeManifest.Parse("{ \"geometry\": " + json + " }");

        act.Should().Throw<FormatException>();
    }

    /// <summary>A file names the manifest it was written under by this hash, so new optional parts must not change it. A change to the manifest itself does.</summary>
    [Fact]
    public void The_hash_of_a_manifest_without_the_new_parts_is_what_it_was()
    {
        ScopeManifest.LoadDefault().ComputeHash().Should().Be("d2918c85259e39c23d1adce418dbc936664c60dd846c81e409cbc8b9ecb5e05b");
        ScopeManifest.LoadWide().ComputeHash().Should().Be("5dc3a2030c54a56787221ae5c8386fe90b0320e86103e6899ddb2945b3b07df3");
    }

    [Theory]
    [InlineData("revitWarnings")]
    [InlineData("viewElements")]
    [InlineData("elementOverrides")]
    [InlineData("scheduleCells")]
    public void A_switch_counts_in_the_hash_and_the_scope_only_when_it_is_on(string name)
    {
        ScopeManifest With(string value) => ScopeManifest.Parse("{ \"" + name + "\": " + value + " }");
        var without = ScopeManifest.Parse("{ }");

        With("false").ComputeHash().Should().Be(without.ComputeHash(), "a file that exists names its manifest by the hash");
        CanonicalJson.Serialize(With("false").ToScope()).Should().Be(CanonicalJson.Serialize(without.ToScope())).And.NotContain(name);
        With("true").ComputeHash().Should().NotBe(without.ComputeHash());
        With("true").ToScope().AskedFor().Should().Equal(name);
        ScopeManifest.Parse(CanonicalJson.Serialize(With("true"))).ToScope().AskedFor().Should().Equal(name);
    }

    /// <summary>Also for a manifest of a caller's own that does not deny them: going through them takes time, and they can hold names.</summary>
    [Theory]
    [InlineData("revitWarnings", "Document.GetWarnings")]
    [InlineData("viewElements", "View.#elementsInView")]
    [InlineData("elementOverrides", "View.GetElementOverrides", "View.#hiddenElements")]
    [InlineData("scheduleCells", "TableView.GetCellText")]
    public void What_a_switch_asks_for_is_read_only_then(string name, params string[] members)
    {
        foreach (var load in new Func<ScopeManifest>[] { ScopeManifest.LoadDefault, ScopeManifest.LoadWide, () => ScopeManifest.Parse("{ }") })
        {
            var off = load().DeniedNow().ToList();
            off.Should().Contain(members).And.OnlyHaveUniqueItems();

            var asked = load();
            typeof(ScopeManifest).GetProperty(name, System.Reflection.BindingFlags.IgnoreCase | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!
                .SetValue(asked, true);
            asked.DeniedNow().Should().BeEquivalentTo(off.Except(members), "the other switches stay as they are");
        }

        ScopeManifest.LoadDefault().DeniedMembers!.Single(d => d.Members!.Contains(members[0])).Should()
            .Match<NotCapturedArea>(d => d.Members!.SequenceEqual(members) && d.Reason!.Contains("(" + name + ")"), "a capture without it says how to get it");
    }

    [Fact]
    public void The_default_manifest_denies_the_state_of_the_document()
    {
        ScopeManifest.LoadDefault().DeniedNow().Should().Contain(["Document.PathName", "Document.IsModified", "WorksetPreview.Owner"]);
    }

    [Fact]
    public void Both_manifests_read_the_document_and_its_worksets_and_a_selection_does_not_touch_them()
    {
        foreach (var manifest in new[] { ScopeManifest.LoadDefault(), ScopeManifest.LoadWide() })
        {
            manifest.Roots.Should().ContainSingle(r => r.Source == ScopeSources.Document).Which.Optional.Should().BeFalse();
            manifest.Roots.Should().ContainSingle(r => r.Source == ScopeSources.Worksets).Which.Optional.Should().BeTrue("most documents are not workshared");
        }

        ScopeSources.All.Where(ScopeSources.IsOutsideSelection).Should().BeEquivalentTo("units", "categories", "document", "worksets");
        ScopeSources.IsOutsideSelection(null).Should().BeFalse("a class or a category is a root of elements");
    }

    [Fact]
    public void A_method_that_throws_for_some_objects_names_the_check_that_Revit_offers()
    {
        var kept = ScopeManifest.LoadWide().KeptMethods!.Where(k => k.When is not null).ToDictionary(k => k.Member!, k => k.When);

        kept["Rebar.GetShapeDrivenAccessor"].Should().Be("IsRebarShapeDriven");
        kept["Rebar.GetFreeFormAccessor"].Should().Be("IsRebarFreeForm");
        kept.Values.Should().OnlyContain(w => w!.StartsWith("Is") || w.StartsWith("Has"));
        ScopeManifest.LoadWide().Checks().Should().Contain(kept!, "the walker gets both lists as one")
            .And.Contain("Curve.Period", "IsCyclic").And.Contain("Curve.Length", "IsBound|IsCyclic").And.Contain("FormatOptions.Accuracy", "!UseDefault")
            .And.Contain("FamilyInstance.IsWorkPlaneFlipped", "CanFlipWorkPlane");
        var act = () => ScopeManifest.Parse("""{ "keptMethods": [ { "member": "T.GetX", "when": " ", "reason": "r" } ] }""");
        act.Should().Throw<FormatException>().WithMessage("*when is empty*");
    }

    [Theory]
    [InlineData("null", "appliesWhen?0? is null")]
    [InlineData("{ \"members\": [ \"T.X\" ], \"reason\": \"r\" }", "appliesWhen?0? has no when")]
    [InlineData("{ \"members\": [ \"T.X\" ], \"when\": \"A|\", \"reason\": \"r\" }", "alternative without a name")]
    [InlineData("{ \"members\": [ \"T.X\" ], \"when\": \"!!A\", \"reason\": \"r\" }", "alternative without a name")]
    [InlineData("{ \"members\": [ \"T.X\" ], \"when\": \"A\" }", "appliesWhen?0? has no reason")]
    [InlineData("{ \"when\": \"A\", \"reason\": \"r\" }", "appliesWhen?0? has no members")]
    [InlineData("{ \"members\": [ \"X\" ], \"when\": \"A\", \"reason\": \"r\" }", "not of the form Type.Member")]
    [InlineData("{ \"members\": [ \"T.X\", \"T.X\" ], \"when\": \"A\", \"reason\": \"r\" }", "gives 'T.X' a second check")]
    [InlineData("{ \"members\": [ \"T.GetX\" ], \"when\": \"A\", \"reason\": \"r\" }", "gives 'T.GetX' a second check")]
    public void A_check_is_complete_and_the_only_one_of_its_member_or_fails_the_load(string entry, string expected)
    {
        var act = () => ScopeManifest.Parse(
            "{ \"keptMethods\": [ { \"member\": \"T.GetX\", \"when\": \"B\", \"reason\": \"r\" } ], \"appliesWhen\": [ " + entry + " ] }");

        act.Should().Throw<FormatException>().WithMessage($"*{expected}*");
    }

    [Fact]
    public void Markers_that_every_element_would_have_are_said_once()
    {
        foreach (var manifest in new[] { ScopeManifest.LoadDefault(), ScopeManifest.LoadWide() })
        {
            manifest.DeniedNow().Should().Contain(["Element.Document", "Element.Parameters", "Element.ParametersMap", "Element.GetOrderedParameters", "Element.VersionGuid"]);
            manifest.DeterminismDenyList.Should().NotContain("Element.VersionGuid", "that would write a marker");
        }
    }

    [Fact]
    public void Every_narrowing_changes_the_hash()
    {
        var hashes = new[]
        {
            "{ }", """{ "geometry": "summary" }""", """{ "selection": { "classes": [ "Wall" ] } }""",
            """{ "selection": { "categories": [ "Wall" ] } }""", """{ "selection": { "views": [ "Wall" ] } }""",
            """{ "selection": { "uniqueIds": [ "Wall" ] } }"""
        }.Select(json => ScopeManifest.Parse(json).ComputeHash());

        hashes.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void The_wide_manifest_is_the_default_one_and_every_other_element()
    {
        var normal = ScopeManifest.LoadDefault();
        var wide = ScopeManifest.LoadWide();

        wide.Roots.Take(normal.Roots.Count).Should().BeEquivalentTo(normal.Roots, o => o.WithStrictOrdering(), "an area keeps its name");
        wide.Roots.Skip(normal.Roots.Count).Should().ContainSingle().Which.Source.Should().Be(ScopeSources.Elements);
        wide.DeterminismDenyList.Should().Equal(normal.DeterminismDenyList);
        wide.KeptMethods!.Select(k => k.Member).Should().Contain(normal.KeptMethods!.Select(k => k.Member)).And.Contain("Group.GetMemberIds");
        wide.UnorderedMembers.Should().Contain(normal.UnorderedMembers).And.OnlyHaveUniqueItems();
        wide.UnorderedCollectionTypes.Should().Contain(normal.UnorderedCollectionTypes).And.OnlyHaveUniqueItems();
        wide.Excluded!.Select(e => e.Reason).Concat(wide.DeniedMembers!.Select(d => d.Reason)).Concat(wide.KeptMethods!.Select(k => k.Reason))
            .Should().OnlyContain(r => r!.EndsWith("."));
        wide.DeniedMembers!.SelectMany(d => d.Members!).Should().Contain(["PanelScheduleTemplate.GetTableData", "View.TemporaryViewModes"])
            .And.NotIntersectWith(wide.KeptMethods!.Select(k => k.Member!));

        wide.NotCaptured.Should().HaveCountGreaterThan(normal.NotCaptured.Count);
        wide.NotCaptured.SelectMany(a => a.Members ?? []).Should().Equal("Autodesk.Revit.DB.Element.IsHidden");

        wide.ToScope().Should().BeEquivalentTo(new CaptureScope { AllElements = true, Geometry = "full", RebuildTested = false });
        normal.ToScope().Should().BeEquivalentTo(new CaptureScope { AllElements = false, Geometry = "full", RebuildTested = false });
        wide.ComputeHash().Should().NotBe(normal.ComputeHash());
    }

    [Fact]
    public void The_scope_says_the_shapes_were_not_tested_only_when_full_shapes_were_not()
    {
        var manifest = ScopeManifest.LoadWide();
        var untested = manifest.ComputeHash();
        manifest.TestRebuild.Should().BeFalse("the test reads every shape twice, so it is asked for");

        manifest.TestRebuild = true;
        // Absent, as in every capture before the field, when every shape was tested: the file does not change.
        manifest.ToScope().RebuildTested.Should().BeNull();
        CanonicalJson.Serialize(manifest.ToScope()).Should().NotContain("rebuildTested");
        manifest.ComputeHash().Should().Be(untested, "how the shapes were captured is not what was captured");

        manifest.TestRebuild = false;
        CanonicalJson.Serialize(manifest.ToScope()).Should().Contain("\"rebuildTested\": false");
        manifest.Geometry = GeometryLevel.Summary;
        manifest.ToScope().RebuildTested.Should().BeNull("an outline has no faces to test");
        manifest.Geometry = GeometryLevel.None;
        manifest.ToScope().RebuildTested.Should().BeNull();
    }

    [Fact]
    public void A_manifest_file_cannot_ask_for_the_rebuild_test()
    {
        ScopeManifest.Parse("""{ "roots": [ { "class": "Material" } ] }""").TestRebuild.Should().BeFalse();
        var act = () => ScopeManifest.Parse("""{ "roots": [ { "class": "Material" } ], "testRebuild": true }""");
        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void What_Revit_calculates_is_denied_and_what_it_stores_is_not()
    {
        ScopeManifest.LoadWide().DeniedMembers!.SelectMany(d => d.Members!).Should()
            .Contain([
                "Connector.Flow", "Connector.Direction", "Connector.DuctSystemType", "Connector.PipeSystemType", "Connector.ElectricalSystemType",
                "MechanicalSystem.IsWellConnected", "PipingSystem.IsWellConnected", "ElectricalSystem.Length", "ElectricalSystem.VoltageDrop",
                "ColorFillScheme.GetEntries",
                "APIObject.IsReadOnly", "AssetProperty.IsReadOnly", "Element.IsModifiable", "Dimension.AreReferencesAvailable"])
            .And.NotContain([
                "MEPSystem.IsMultipleNetwork", "EnergyDataSettings.ReportsFolder", "PrintSetting.PrintParameters",
                "SunAndShadowSettings.ActiveFrame", "SunAndShadowSettings.ActiveFrameTime"]);
    }

    [Theory]
    [InlineData("""{ "selection": { } }""", "selection has no list")]
    [InlineData("""{ "selection": { "classes": [] } }""", "selection.classes is empty")]
    [InlineData("""{ "selection": { "categories": [ "" ] } }""", "selection.categories has an entry without a name")]
    [InlineData("""{ "selection": { "class": [ "Wall" ] } }""", "class")]
    [InlineData("""{ "excluded": [ null ] }""", "excluded?0? is null")]
    [InlineData("""{ "excluded": [ { "area": "a", "reason": "r" } ] }""", "excluded?0? has no class")]
    [InlineData("""{ "excluded": [ { "area": "a", "class": "Wall" } ] }""", "excluded?0? has no reason")]
    [InlineData("""{ "deniedMembers": [ null ] }""", "deniedMembers?0? is null")]
    [InlineData("""{ "deniedMembers": [ { "area": "a", "members": [ "T.X" ] } ] }""", "deniedMembers?0? has no reason")]
    [InlineData("""{ "deniedMembers": [ { "area": "a", "reason": "r" } ] }""", "deniedMembers?0? has no members")]
    [InlineData("""{ "deniedMembers": [ { "area": "a", "reason": "r", "members": [ "T.X", "T.X" ] } ] }""", "deniedMembers?0? repeats member 'T.X'")]
    [InlineData("""{ "notCaptured": [ { "area": "a", "reason": "r" } ], "deniedMembers": [ { "area": "a", "reason": "r", "members": [ "T.X" ] } ] }""", "deniedMembers?0? repeats area 'a'")]
    public void What_narrows_a_capture_is_complete_or_fails_the_load(string json, string expected)
    {
        var act = () => ScopeManifest.Parse(json);

        act.Should().Throw<FormatException>().WithMessage($"*{expected}*");
    }

    [Fact]
    public void An_exclusion_is_for_the_class_itself()
    {
        var any = new ExcludedElements { Class = "Wall" };
        any.Matches("Autodesk.Revit.DB.Wall", () => true).Should().BeTrue();
        any.Matches("Autodesk.Revit.DB.WallType", () => true).Should().BeFalse();

        var bare = new ExcludedElements { Class = "Autodesk.Revit.DB.Element", WithoutCategory = true };
        bare.Matches("Autodesk.Revit.DB.Element", () => false).Should().BeTrue();
        bare.Matches("Autodesk.Revit.DB.Element", () => true).Should().BeFalse();
    }
}
