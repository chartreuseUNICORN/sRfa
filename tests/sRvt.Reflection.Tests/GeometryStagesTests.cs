using System;
using System.Diagnostics;
using System.Linq;
using sRvt.Geometry;

namespace sRvt.Reflection.Tests;

public class GeometryStagesTests
{
    private static readonly long Ms = Stopwatch.Frequency / 1000;

    /// <summary>A clock that the test moves by hand, in milliseconds.</summary>
    private static (GeometryStages Stages, Action<int> Advance) Clocked()
    {
        long now = 0;
        var stages = new GeometryStages { Clock = () => now };
        return (stages, ms => now += ms * Ms);
    }

    [Fact]
    public void A_stage_inside_another_is_not_counted_in_it_so_the_stages_add_up()
    {
        var (stages, advance) = Clocked();
        using (GeometryStages.Enter(stages, "outer"))
        {
            advance(10);
            using (GeometryStages.Enter(stages, "inner"))
                advance(20);
            advance(5);
            using (GeometryStages.Enter(stages, "inner"))
                advance(1);
        }

        advance(100); // between stages: in no stage
        stages.Lines(total: 50 * Ms).Take(4).Should().Equal(
            "          21 ms         2 x   42.0 %  inner",
            "          15 ms         1 x   30.0 %  outer",
            "          14 ms               28.0 %  other (not in a stage)",
            "          50 ms              100.0 %  total");
        stages.Ticks.Should().Be(36 * Ms);
    }

    [Fact]
    public void A_stage_that_throws_ends_and_the_next_one_is_not_charged_to_it()
    {
        var (stages, advance) = Clocked();
        FluentActions.Invoking(() =>
        {
            using (GeometryStages.Enter(stages, "failing"))
            {
                advance(3);
                throw new InvalidOperationException();
            }
        }).Should().Throw<InvalidOperationException>();
        using (GeometryStages.Enter(stages, "next"))
            advance(7);

        stages.Lines(total: null).Take(3).Should().Equal(
            "           7 ms         1 x   70.0 %  next",
            "           3 ms         1 x   30.0 %  failing",
            "          10 ms              100.0 %  total");
    }

    [Fact]
    public void A_resumed_stage_adds_time_but_no_call()
    {
        var (stages, advance) = Clocked();
        using (GeometryStages.Enter(stages, "placement"))
            advance(2);
        using (GeometryStages.Enter(stages, "placement", counted: false))
            advance(2);

        stages.Lines(total: null).First().Should().Be("           4 ms         1 x  100.0 %  placement");
    }

    [Fact]
    public void Without_stages_a_stage_is_the_default_one_and_does_nothing()
    {
        var scope = GeometryStages.Enter(null, "anything");
        scope.Should().Be(default(GeometryStage));
        scope.Dispose();
    }

    [Fact]
    public void Counts_and_the_slowest_classes_and_elements_name_classes_only()
    {
        var stages = new GeometryStages { ElementsAsked = 12, ElementsWithShapes = 3, TestsReused = 1, ShapesTested = 2, Solids = 4, Faces = 24, SolidsWithTriangles = 1 };
        stages.ShapeRead("a");
        stages.ShapeRead("b");
        stages.ShapeRead("a");
        for (var i = 1; i <= 12; i++)
            stages.Element(i % 2 == 0 ? "Wall" : "Duct", i * Ms);
        stages.Element("Pipe", 12 * Ms); // as slow as the slowest Wall, which came first

        var lines = stages.Lines(total: null, classes: 2).ToList();
        lines.SkipWhile(l => l != "  counts:").Should().Equal(
            "  counts:",
            "          12     elements asked",
            "           3     elements with shapes",
            "           2     distinct shapes",
            "           2     shapes tested",
            "           1     shapes whose test was reused",
            "           4     solids",
            "          24     faces",
            "           1     solids that needed triangles",
            "           0     rebuild creates served by the object reading made",
            "           0     parts recognised by their fingerprint, not read",
            "  slowest classes (first 2):",
            "          42 ms         6 x  Wall",
            "          36 ms         6 x  Duct",
            "  slowest elements (first 10):",
            "          12 ms  Wall",
            "          12 ms  Pipe",
            "          11 ms  Duct",
            "          10 ms  Wall",
            "           9 ms  Duct",
            "           8 ms  Wall",
            "           7 ms  Duct",
            "           6 ms  Wall",
            "           5 ms  Duct",
            "           4 ms  Wall");
        stages.ElementTicks.Should().Be(90 * Ms);
    }

    [Fact]
    public void Exceptions_are_charged_to_the_innermost_open_stage_and_listed_most_first()
    {
        var (stages, _) = Clocked();
        stages.Exception("System.ArgumentException");
        using (GeometryStages.Enter(stages, "outer"))
        {
            stages.Exception("System.InvalidOperationException");
            using (GeometryStages.Enter(stages, "inner"))
            {
                stages.Exception("System.InvalidOperationException");
                stages.Exception("System.InvalidOperationException");
            }
        }

        stages.Exceptions.Should().Be(4);
        stages.IsEmpty.Should().BeFalse();
        stages.Lines(total: null).SkipWhile(l => !l.StartsWith("  first-chance", StringComparison.Ordinal)).Take(4).Should().Equal(
            "  first-chance exceptions by stage and type, while the profile ran:",
            "           2     inner: System.InvalidOperationException",
            "           1     (not in a geometry stage): System.ArgumentException",
            "           1     outer: System.InvalidOperationException");
    }

    [Fact]
    public void A_binder_is_listed_under_the_name_of_its_user_once_asked_for()
    {
        var stages = new GeometryStages();
        stages.Lines(total: null).Should().NotContain(l => l.Contains("binder,"));

        stages.Binder(GeometryStages.TestBinder).Should().BeSameAs(stages.Binder(GeometryStages.TestBinder));
        stages.Lines(total: null).SkipWhile(l => !l.StartsWith("  binder,", StringComparison.Ordinal)).Take(3).Should().Equal(
            "  binder, rebuild test:",
            "           0     objects asked for (not nested)",
            "   0 / 0 / 0       of which proven / unproven / failed");
    }
}
