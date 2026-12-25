using System;
using System.Linq;
using sRvt.Addin;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

/// <summary>What the dialog before a project capture offers, and what each choice means.</summary>
public class CaptureChoicesTests
{
    [Fact]
    public void The_default_is_every_element_with_full_shapes_and_nothing_removed()
    {
        var choices = new CaptureChoices();

        choices.ToManifest().ComputeHash().Should().Be(ScopeManifest.LoadWide().ComputeHash());
        choices.Shapes.Should().Be(GeometryLevel.Full);
        choices.Remove.Should().BeFalse();
        choices.TestRebuild.Should().BeFalse();
        choices.ToManifest().TestRebuild.Should().BeFalse();
        choices.Limit.Should().Be(CaptureLimit.Floor);
        choices.Problem.Should().BeNull();
    }

    [Fact]
    public void Project_settings_and_types_are_the_default_scope_of_the_library() =>
        new CaptureChoices { EveryElement = false }.ToManifest().ComputeHash().Should().Be(ScopeManifest.LoadDefault().ComputeHash());

    [Theory]
    [InlineData(false, GeometryLevel.Summary)]
    [InlineData(false, GeometryLevel.None)]
    [InlineData(true, GeometryLevel.Full)]
    [InlineData(true, GeometryLevel.None)]
    public void The_manifest_reads_what_was_chosen(bool everyElement, GeometryLevel shapes)
    {
        var manifest = new CaptureChoices { EveryElement = everyElement, Shapes = shapes }.ToManifest();

        manifest.Geometry.Should().Be(shapes);
        manifest.Roots.Any(r => r.Source == ScopeSources.Elements).Should().Be(everyElement);
    }

    [Theory]
    [InlineData(GeometryLevel.Full, true)]
    [InlineData(GeometryLevel.Summary, false)]
    [InlineData(GeometryLevel.None, false)]
    public void The_rebuild_test_is_asked_for_only_with_full_shapes(GeometryLevel shapes, bool asked)
    {
        var choices = new CaptureChoices { Shapes = shapes, TestRebuild = true };

        choices.ToManifest().TestRebuild.Should().Be(asked);
        choices.ToManifest().ComputeHash().Should().Be(new CaptureChoices { Shapes = shapes }.ToManifest().ComputeHash());
    }

    private static readonly string Wall = typeof(FakeApi.Wall).FullName!;

    private static CaptureChoices Narrowed(CaptureSubject subject) =>
        new() { Subject = subject, Inventory = CollectorQueryTests.Inventory(["w1"]) };

    [Fact]
    public void Chosen_classes_are_read_with_the_units_and_nothing_else()
    {
        var choices = Narrowed(CaptureSubject.Classes);
        choices.Problem.Should().Contain("at least one class");
        choices.Classes.Add(Wall);

        var manifest = choices.ToManifest();

        choices.Problem.Should().BeNull();
        choices.Matches.Should().Be(2);
        manifest.Roots.Select(r => r.Source).Should().BeEquivalentTo([ScopeSources.Units, ScopeSources.Document, ScopeSources.Worksets, ScopeSources.Elements]);
        manifest.Selection!.Classes.Should().Equal(Wall);
        manifest.Selection.Problems().Should().BeEmpty();
        manifest.DrillDepth.Should().Be(1);
        manifest.ToScope().DrillDepth.Should().Be(1);
        manifest.Geometry.Should().Be(GeometryLevel.Full);
        choices.Limit.Should().NotBeNull("chosen elements can be most of a model");
    }

    [Fact]
    public void Object_styles_alone_read_no_element()
    {
        var choices = Narrowed(CaptureSubject.Classes);
        choices.Classes.Add(CaptureChoices.ObjectStyles);

        var manifest = choices.ToManifest();

        choices.Problem.Should().BeNull();
        manifest.Roots.Select(r => r.Source).Should().BeEquivalentTo([ScopeSources.Units, ScopeSources.Document, ScopeSources.Worksets, ScopeSources.Categories]);
        manifest.Selection.Should().BeNull();
        manifest.Geometry.Should().Be(GeometryLevel.None, "without a selection it would be that of every element");
    }

    [Fact]
    public void A_query_is_read_as_the_elements_it_selects()
    {
        var choices = Narrowed(CaptureSubject.Query);
        choices.Problem.Should().NotBeNull();
        choices.Matches.Should().BeNull();
        choices.Query = "OfCategory(BuiltInCategory.OST_Doors)";
        choices.Problem.Should().Contain("matches no element");
        choices.Query = "OfClass(typeof(Wall))";
        choices.DrillDepth = 0;

        choices.Problem.Should().BeNull();
        choices.Matches.Should().Be(2);
        choices.ToManifest().Selection!.UniqueIds.Should().Equal("w1", "w2");
        choices.ToManifest().DrillDepth.Should().BeNull();
    }

    /// <summary>A text is removed where it repeats only if the element that holds it was read.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void With_a_removal_the_project_information_is_read_too_and_the_report_says_so(bool query)
    {
        var choices = Narrowed(query ? CaptureSubject.Query : CaptureSubject.Classes);
        choices.Classes.Add(Wall);
        choices.Query = "OfClass(typeof(Wall))";
        choices.ScopeText.Should().NotContain("ProjectInfo");

        choices.Remove = true;

        var selection = choices.ToManifest().Selection!;
        if (!query)
            selection.Classes.Should().BeEquivalentTo([Wall, typeof(FakeApi.ProjectInfo).FullName!]);
        else
            selection.UniqueIds.Should().BeEquivalentTo("i1", "w1", "w2");
        choices.ScopeText.Should().Contain("ProjectInfo");
        choices.Matches.Should().Be(2, "it was not the person who chose it");
    }

    [Fact]
    public void Parameters_and_properties_can_be_left_out_but_not_everything()
    {
        var choices = new CaptureChoices { Properties = false };
        choices.ToManifest().ToScope().Members.Should().BeFalse();
        choices.ToManifest().ToScope().Parameters.Should().BeNull();
        choices.ScopeText.Should().Contain("without properties");

        choices.Parameters = false;
        choices.ToManifest().ToScope().Parameters.Should().BeFalse();
        choices.Problem.Should().BeNull();
        choices.Remove = true;
        choices.Problem.Should().Contain("Removing needs");
        choices.Remove = false;
        choices.Shapes = GeometryLevel.None;
        choices.Problem.Should().Contain("at least one");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_drill_depth_does_nothing_unless_elements_are_chosen(bool everyElement)
    {
        var choices = new CaptureChoices { EveryElement = everyElement, DrillDepth = 5 };

        choices.ToManifest().DrillDepth.Should().BeNull();
        choices.ToManifest().ComputeHash().Should().Be((everyElement ? ScopeManifest.LoadWide() : ScopeManifest.LoadDefault()).ComputeHash());
        choices.ScopeText.Should().NotContain("level(s)");
    }

    [Fact]
    public void The_warnings_of_Revit_are_read_only_when_asked_for()
    {
        var choices = Narrowed(CaptureSubject.Classes);
        choices.Classes.Add(Wall);
        choices.ToManifest().ToScope().RevitWarnings.Should().BeNull();

        choices.RevitWarnings = true;

        choices.ToManifest().ToScope().RevitWarnings.Should().BeTrue();
        choices.ToManifest().Roots.Should().Contain(r => r.Source == ScopeSources.Document, "the warnings are on its node");
        choices.ScopeText.Should().Contain("warnings");
    }

    [Fact]
    public void What_takes_long_in_views_is_read_only_when_asked_for()
    {
        var choices = new CaptureChoices { Subject = CaptureSubject.Everything };
        choices.ToManifest().ToScope().AskedFor().Should().BeEmpty();

        choices.ViewElements = true;
        choices.ToManifest().ToScope().AskedFor().Should().Equal("viewElements");
        choices.ElementOverrides = true;
        choices.ToManifest().ToScope().AskedFor().Should().Equal("viewElements", "elementOverrides");
        choices.ScheduleCells = true;
        choices.ToManifest().ToScope().AskedFor().Should().Equal("viewElements", "elementOverrides", "scheduleCells");
        choices.ScopeText.Should().Contain("each view shows").And.Contain("overrides").And.Contain("schedule cells");
    }

    /// <summary>The capture would otherwise say that it was asked for what it cannot have.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_takes_long_in_views_is_not_asked_for_where_no_view_is_read_with_its_properties(bool settings)
    {
        var choices = new CaptureChoices
        {
            Subject = settings ? CaptureSubject.Settings : CaptureSubject.Everything, Properties = settings,
            ViewElements = true, ElementOverrides = true, ScheduleCells = true
        };

        choices.ToManifest().ToScope().AskedFor().Should().BeEmpty();
        choices.ScopeText.Should().NotContain("view").And.NotContain("schedule");
    }

    [Fact]
    public void The_standards_are_full_names_without_repeats() =>
        CaptureChoices.Standards.Should().OnlyHaveUniqueItems().And.OnlyContain(c => c.StartsWith("Autodesk.Revit.DB."));

    [Fact]
    public void Every_category_of_the_default_policy_is_offered_ticked_and_in_words()
    {
        CaptureChoices.AvailableCategories.Should()
            .BeEquivalentTo(RedactionPolicy.LoadDefault().Rules.Select(r => r.Category).Distinct());
        new CaptureChoices().Categories.Should().BeEquivalentTo(CaptureChoices.AvailableCategories);
        CaptureChoices.AvailableCategories.Should().OnlyContain(c => CaptureChoices.Label(c) != c);
        CaptureChoices.AvailableCategories.Select(CaptureChoices.Label).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Removing_nothing_is_a_problem_only_when_the_removal_is_on()
    {
        var choices = new CaptureChoices { Remove = true };
        choices.Problem.Should().BeNull();
        choices.Categories.Clear();
        choices.Problem.Should().NotBeNull();
        choices.Remove = false;
        choices.Problem.Should().BeNull();
    }

    [Fact]
    public void Reading_every_element_has_the_limit_of_its_size_and_the_notice_says_which()
    {
        var choices = new CaptureChoices { Elements = 28_551 };

        choices.Limit.Should().Be(CaptureLimit.ForElements(28_551));
        choices.Notice.Should().Contain("63 minutes (15 minutes and 0.1 seconds for each element, at most 4 hours; this model has 28,551 elements)")
            .And.Contain("does not respond").And.Contain("no way to cancel");
        choices.EveryElement = false;
        choices.Limit.Should().BeNull();
        choices.LimitText.Should().BeNull();
        choices.Notice.Should().Contain("does not respond").And.NotContain("minutes");
    }

    [Fact]
    public void A_limit_set_instead_of_the_rule_is_said_without_it()
    {
        var choices = new CaptureChoices { Elements = 28_551, EveryElementLimit = TimeSpan.FromMinutes(2) };

        choices.Limit.Should().Be(TimeSpan.FromMinutes(2));
        choices.LimitText.Should().Be("2 minutes");
    }

    [Theory]
    [InlineData(0, 15.0)]
    [InlineData(-5, 15.0)]
    [InlineData(1_000, 17.0)]
    [InlineData(28_551, 63.0)]
    [InlineData(135_000, 240.0)]
    [InlineData(10_000_000, 240.0)]
    public void The_limit_is_a_floor_and_a_tenth_of_a_second_an_element_up_to_a_ceiling(int elements, double minutes)
    {
        CaptureLimit.ForElements(elements).TotalMinutes.Should().BeApproximately(minutes, 1e-9);
    }

    /// <summary>The model the rule was set by: 28,551 elements estimated at 22 minutes in December 2026.</summary>
    [Fact]
    public void The_model_that_set_the_rule_has_more_than_twice_its_estimate()
    {
        CaptureLimit.ForElements(28_551).Should().BeGreaterThan(TimeSpan.FromMinutes(2 * 22));
    }

    private static ModelInventory FamilyInventory() => new(
        new[]
        {
            new InventoryElement("plane", typeof(FakePlane), false, "OST_CLines", "Reference Planes"),
            new InventoryElement("text", typeof(FakeText), false, "OST_TextNotes", "Text Notes")
        },
        typeof(FakeBase), new[] { typeof(FakeBase), typeof(FakePlane), typeof(FakeText) }, name => name, () => null);

    private class FakeBase;
    private sealed class FakePlane : FakeBase;
    private sealed class FakeText : FakeBase;

    private static CaptureChoices Family() => new() { Projects = false, Families = true, TestRebuild = true };

    [Fact]
    public void A_family_starts_with_everything_which_needs_no_scope()
    {
        Family().ToFamilyScope().Should().BeNull();
        Family().Limit.Should().BeNull();
        Family().OffersRemoval.Should().BeFalse();
        Family().Notice.Should().Contain("family");
    }

    [Theory]
    [InlineData(GeometryLevel.Full, false, "full", false)]
    [InlineData(GeometryLevel.Summary, true, "summary", null)]
    [InlineData(GeometryLevel.None, true, "none", null)]
    public void A_family_with_less_geometry_says_so_in_its_scope(GeometryLevel shapes, bool test, string level, bool? tested)
    {
        CaptureChoices choices = Family();
        choices.Shapes = shapes;
        choices.TestRebuild = test;

        choices.Problem.Should().BeNull();
        choices.ToFamilyScope().Should().BeEquivalentTo(new CaptureScope { AllElements = true, Geometry = level, RebuildTested = tested });
    }

    [Fact]
    public void A_family_can_be_narrowed_like_a_project()
    {
        CaptureChoices choices = Family();
        choices.Subject = CaptureSubject.Settings;
        choices.ToFamilyScope()!.AllElements.Should().BeFalse();

        choices.Inventory = FamilyInventory();
        choices.Subject = CaptureSubject.Classes;
        choices.Classes.Add(CaptureChoices.ObjectStyles);
        choices.ToFamilyScope()!.AllElements.Should().BeFalse("no element was chosen");
        choices.Classes.Add(typeof(FakePlane).FullName!);
        choices.Matches.Should().Be(1);
        choices.ToFamilyScope()!.Selection!.Classes.Should().Equal(typeof(FakePlane).FullName);

        choices.Subject = CaptureSubject.Query;
        choices.Query = "OfCategory(BuiltInCategory.OST_TextNotes)";
        choices.ToFamilyScope()!.Selection!.UniqueIds.Should().Equal("text");
        choices.Query = "OfCategory(BuiltInCategory.OST_Walls)";
        choices.Problem.Should().Contain("family");
    }

    [Fact]
    public void A_query_for_a_folder_is_checked_before_a_file_is_open_and_again_in_each()
    {
        var folder = new CaptureChoices
        {
            Folder = true, Families = true, Subject = CaptureSubject.Query, Query = "OfCategory(BuiltInCategory.OST_TextNotes)",
            Inventory = new ModelInventory(typeof(FakeBase), new[] { typeof(FakeBase), typeof(FakeText) }, name => name)
        };
        folder.Problem.Should().BeNull();
        folder.Matches.Should().BeNull();
        folder.Inventory.Classes.Select(c => c.Name).Should().Equal(nameof(FakeText));
        folder.OffersRemoval.Should().BeFalse();

        CaptureChoices family = folder.For(true, 0, FamilyInventory());
        family.Matches.Should().Be(1);
        family.Limit.Should().BeNull();
        CaptureChoices project = folder.For(false, 28_551, new ModelInventory(
            Array.Empty<InventoryElement>(), typeof(FakeBase), new[] { typeof(FakeBase) }, name => name, () => null));
        project.Problem.Should().Contain("no element of this model");
        project.Limit.Should().Be(CaptureLimit.ForElements(28_551));

        folder.Query = "OfCategory(";
        folder.Problem.Should().NotBeNull();
    }
}
