using System;
using System.Diagnostics;
using System.Linq;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

public class ReleasedObjectPurgeTests
{
    private static readonly long Ms = Stopwatch.Frequency / 1000;
    private static readonly long Interval = (long)ReleasedObjectPurge.Interval.TotalMilliseconds * Ms;

    [Fact]
    public void It_waits_the_interval_from_the_start_and_from_the_end_of_the_last_purge()
    {
        long now = 1000;
        var purges = 0;
        var purge = new ReleasedObjectPurge(() =>
        {
            purges++;
            now += 2 * Interval; // Longer than the interval itself.
        }, () => now);

        purge.IfDue();
        now += Interval - 1;
        purge.IfDue();
        purges.Should().Be(0);

        now += 1;
        purge.IfDue();
        purge.IfDue();
        now += Interval - 1;
        purge.IfDue();
        purges.Should().Be(1, "a slow purge must not be followed by another at once");

        now += 1;
        purge.IfDue();
        purges.Should().Be(2);
        purge.Line().Should().Be("  released API objects: 2 purges, 2000 ms, which the areas include");
    }

    [Fact]
    public void One_that_throws_is_reported_and_is_the_last()
    {
        long now = 0;
        var purges = 0;
        var purge = new ReleasedObjectPurge(() =>
        {
            purges++;
            now += 3 * Ms;
            throw new InvalidOperationException("not in the report");
        }, () => now);

        now += Interval;
        purge.Invoking(p => p.IfDue()).Should().NotThrow();
        now += 5 * Interval;
        purge.IfDue();

        purges.Should().Be(1);
        purge.Line().Should().Be("  released API objects: 1 purges, 3 ms, which the areas include; the last threw System.InvalidOperationException, and none followed");
    }

    [Fact]
    public void The_timings_give_it_one_line_after_the_areas()
    {
        var timings = new CaptureTimings { Purge = new ReleasedObjectPurge(() => { }, () => 0) };
        timings.Area("elements", 900 * Ms);

        timings.Lines(1).Take(4).Should().Equal(
            "--- time by area ---", "         900 ms         1 x  elements",
            "  released API objects: 0 purges, 0 ms, which the areas include",
            "--- slowest classes (first 1) ---");
    }
}
