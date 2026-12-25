using System;
using System.Diagnostics;
using System.Linq;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

/// <summary>When it checks and what it reports. That a wait frees blocked finalizers is in sRvt.NetFramework.Tests.</summary>
public class FinalizerWaitTests
{
    private static readonly long Ms = Stopwatch.Frequency / 1000;
    private static readonly long Interval = (long)FinalizerWait.Interval.TotalMilliseconds * Ms;

    [Fact]
    public void It_checks_the_interval_after_the_start_and_after_the_end_of_the_last_check()
    {
        long now = 1000;
        var checks = 0;
        var wait = new FinalizerWait(() =>
        {
            checks++;
            now += 2 * Interval; // Longer than the interval itself.
            return true;
        }, () => now);

        wait.IfDue();
        now += Interval - 1;
        wait.IfDue();
        checks.Should().Be(0);

        now += 1;
        wait.IfDue();
        wait.IfDue();
        now += Interval - 1;
        wait.IfDue();
        checks.Should().Be(1, "a slow check must not be followed by another at once");

        now += 1;
        wait.IfDue();
        checks.Should().Be(2);
        wait.Line().Should().Be("  blocked finalizers: 2 waits in 2 checks, 2000 ms, which the areas include; 0 waits reached the limit");
    }

    [Fact]
    public void It_counts_the_waits_apart_from_the_checks_and_those_that_did_not_help()
    {
        long now = 0;
        var results = new bool?[] { null, false, true, null };
        var next = 0;
        var wait = new FinalizerWait(() =>
        {
            now += 3 * Ms;
            return results[next++];
        }, () => now);

        foreach (var _ in results)
        {
            now += Interval;
            wait.IfDue();
        }

        wait.Line().Should().Be("  blocked finalizers: 2 waits in 4 checks, 6 ms, which the areas include; 1 waits reached the limit");
    }

    [Fact]
    public void The_timings_give_it_one_line_after_the_areas()
    {
        var timings = new CaptureTimings { Finalizers = new FinalizerWait(() => null, () => 0) };
        timings.Area("elements", 900 * Ms);

        timings.Lines(1).Take(4).Should().Equal(
            "--- time by area ---", "         900 ms         1 x  elements",
            "  blocked finalizers: 0 waits in 0 checks, 0 ms, which the areas include; 0 waits reached the limit",
            "--- slowest classes (first 1) ---");
    }
}
