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
}
