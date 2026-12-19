using System;
using System.Linq;
using sRvt.Addin;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

/// <summary>What the dialog before a project capture offers, and what each choice means.</summary>
public class CaptureChoicesTests
{
    [Fact]
    public void The_default_is_the_capture_the_command_always_made()
    {
        var choices = new CaptureChoices();

        choices.ToManifest().ComputeHash().Should().Be(ScopeManifest.LoadDefault().ComputeHash());
        choices.Remove.Should().BeFalse();
        choices.Limit.Should().BeNull();
        choices.Problem.Should().BeNull();
    }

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
    public void Reading_every_element_has_the_shared_limit_and_the_notice_says_which()
    {
        var choices = new CaptureChoices { EveryElement = true };

        choices.Limit.Should().Be(CaptureLimit.EveryElement);
        choices.Notice.Should().Contain(CaptureLimit.EveryElement.TotalMinutes + " minutes").And.Contain("does not respond");
        new CaptureChoices().Notice.Should().Contain("does not respond").And.NotContain("minutes");
    }
}
