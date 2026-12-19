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
    public void A_capture_that_stops_says_how_much_is_left_and_where_the_time_went()
    {
        var timings = new CaptureTimings { Elements = 5, GeometryElements = 3 };
        timings.ElementRead();
        timings.ElementRead();
        timings.GeometryRead();
        FluentActions.Invoking(() =>
        {
            using var time = timings.Measure("geometry");
            throw new System.OperationCanceledException();
        }).Should().Throw<System.OperationCanceledException>();

        timings.Progress().Should().Equal(
            "  members: 2 of 5 elements read, 3 left (those outside the scope count as left)",
            "  geometry: 1 of 3 elements read, 2 left");
        timings.Lines(2).Should().ContainSingle(l => l.EndsWith("1 x  geometry"));
    }
}
