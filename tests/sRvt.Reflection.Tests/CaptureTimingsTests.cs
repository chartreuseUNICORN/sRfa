using System.Diagnostics;
using System.Linq;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

public class CaptureTimingsTests
{
    [Fact]
    public void Times_are_added_up_and_the_slowest_come_first()
    {
        var timings = new CaptureTimings();
        var ms = Stopwatch.Frequency / 1000;
        timings.Area("materials", 5 * ms);
        timings.Area("elements", 900 * ms);
        timings.Class("Wall", 20 * ms);
        timings.Class("View", 15 * ms);
        timings.Class("View", 15 * ms);
        timings.Class("Door", 1 * ms);
        timings.Member(typeof(string), "Length", 3 * ms);

        timings.Lines(2).Should().Equal(
            "--- time by area ---", "         900 ms         1 x  elements", "           5 ms         1 x  materials",
            "--- slowest classes (first 2) ---", "          30 ms         2 x  View", "          20 ms         1 x  Wall",
            "--- slowest members (first 2) ---", "           3 ms         1 x  System.String.Length");
    }

    [Fact]
    public void The_stages_of_the_geometry_follow_the_areas_and_the_rest_of_the_geometry_area_is_other()
    {
        long now = 0;
        var ms = Stopwatch.Frequency / 1000;
        var timings = new CaptureTimings();
        timings.Geometry.Clock = () => now;
        timings.Area("elements", 900 * ms);
        timings.Area("geometry", 100 * ms);
        using (sRvt.Geometry.GeometryStages.Enter(timings.Geometry, "shape hash"))
            now += 60 * ms;
        timings.Class("Wall", 20 * ms);

        var lines = timings.Lines(1).ToList();
        lines.Should().StartWith(new[]
        {
            "--- time by area ---", "         900 ms         1 x  elements", "         100 ms         1 x  geometry",
            "--- time in geometry by stage (own time; a stage inside another is not in it) ---",
            "          60 ms         1 x   60.0 %  shape hash",
            "          40 ms               40.0 %  other (not in a stage)",
            "         100 ms              100.0 %  total"
        });
        lines.Should().ContainInOrder("  counts:", "--- slowest classes (first 1) ---", "          20 ms         1 x  Wall");
    }

    [Fact]
    public void Geometry_stages_are_timed_only_when_asked_for()
    {
        var plain = new CaptureTimings();
        using (sRvt.Geometry.GeometryStages.Enter(plain.GeometryToTime, "shape hash"))
            plain.GeometryToTime.Should().BeNull();
        plain.Geometry.IsEmpty.Should().BeTrue();

        var profiled = new CaptureTimings { StageGeometry = true };
        using (sRvt.Geometry.GeometryStages.Enter(profiled.GeometryToTime, "shape hash"))
            profiled.GeometryToTime.Should().BeSameAs(profiled.Geometry);
        profiled.Geometry.IsEmpty.Should().BeFalse();
    }

    [Fact]
    public void Classes_and_members_can_be_listed_to_different_lengths()
    {
        var ms = Stopwatch.Frequency / 1000;
        var timings = new CaptureTimings();
        timings.Class("Wall", 2 * ms);
        timings.Class("View", 1 * ms);
        timings.Member(typeof(string), "Length", 3 * ms);
        timings.Member(typeof(string), "Chars", 1 * ms);

        timings.Lines(1, 2).Should().Equal(
            "--- time by area ---",
            "--- slowest classes (first 1) ---", "           2 ms         1 x  Wall",
            "--- slowest members (first 2) ---", "           3 ms         1 x  System.String.Length", "           1 ms         1 x  System.String.Chars");
        timings.ClassTicks.Should().Be(3 * ms);
    }

    [Fact]
    public void Numbers_recorded_as_0_are_counted_by_member_and_listed_to_the_same_length()
    {
        var timings = new CaptureTimings();
        foreach (var member in new[] { "C", "B", "A", "B" })
            timings.DoubleZeroed(member);

        timings.Lines(1, 2).Should().Equal(
            "--- time by area ---", "--- slowest classes (first 1) ---", "--- slowest members (first 2) ---",
            "--- numbers Revit had not set, recorded as 0 (first 2 of 3 members) ---", "         2 x  B", "         1 x  A");
    }

    [Fact]
    public void A_capture_that_stops_says_how_much_is_left_and_where_the_time_went()
    {
        var timings = new CaptureTimings { Elements = 5, GeometryElements = 3 };
        timings.ElementRead();
        timings.ElementRead();
        timings.GeometryRead();
        FluentActions.Invoking(() =>
        {
            using var time = timings.Measure("geometry");
            using var stage = sRvt.Geometry.GeometryStages.Enter(timings.Geometry, "read surfaces");
            throw new System.OperationCanceledException();
        }).Should().Throw<System.OperationCanceledException>();

        timings.Progress().Should().Equal(
            "  members: 2 of 5 elements read, 3 left (those outside the scope count as left)",
            "  geometry: 1 of 3 elements read, 2 left");
        timings.Lines(2).Should().ContainSingle(l => l.EndsWith("1 x  geometry"))
            .And.ContainSingle(l => l.EndsWith("%  read surfaces"), "the stages so far are in the report of a capture that timed out");
    }
}
