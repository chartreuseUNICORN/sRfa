using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using sRvt.Capture.Project;
using sRvt.Reflection.Walker;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

public class CaptureLimitTests
{
    [Fact]
    public void A_capture_that_takes_too_long_is_stopped_and_gives_nothing()
    {
        var watch = Stopwatch.StartNew();
        CaptureLimit.Run<string>(TimeSpan.FromMilliseconds(20), stop =>
        {
            while (watch.Elapsed < TimeSpan.FromSeconds(30))
            {
                stop.ThrowIfCancellationRequested();
                Thread.Sleep(1);
            }

            return "finished";
        }).Should().BeNull();
    }

    [Fact]
    public void Without_a_limit_or_within_it_the_capture_is_returned()
    {
        CaptureLimit.Run(null, stop => stop.IsCancellationRequested ? "stopped" : "made").Should().Be("made");
        CaptureLimit.Run(TimeSpan.FromMinutes(5), _ => "made").Should().Be("made");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(28551)]
    [InlineData(135000)]
    [InlineData(int.MaxValue)]
    public void The_limit_enforced_is_the_whole_minutes_that_are_shown(int elements)
    {
        var limit = CaptureLimit.ForElements(elements);

        (limit.Ticks % TimeSpan.TicksPerMinute).Should().Be(0, "a whole number of minutes");
        limit.TotalMinutes.Should().Be(Math.Floor(limit.TotalMinutes));
        CaptureLimit.Minutes(limit).Should().Be(limit.TotalMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " minutes");
        limit.Should().BeLessThanOrEqualTo(CaptureLimit.Ceiling).And.BeGreaterThanOrEqualTo(CaptureLimit.Floor);
    }

    [Fact]
    public void The_limit_of_28551_elements_is_63_minutes()
    {
        CaptureLimit.ForElements(28551).Should().Be(TimeSpan.FromMinutes(63));
        CaptureLimit.Minutes(CaptureLimit.ForElements(28551)).Should().Be("63 minutes");
    }

    [Fact]
    public void A_cancellation_that_is_not_the_limit_is_an_ordinary_failure()
    {
        FluentActions.Invoking(() => CaptureLimit.Run<string>(null, _ => throw new OperationCanceledException()))
            .Should().Throw<OperationCanceledException>();
    }

    private sealed class Part(List<string> read, Action act)
    {
        public int First { get { read.Add("First"); act(); return 1; } }
        public int Second { get { read.Add("Second"); return 2; } }
    }

    private sealed class Whole(Part part)
    {
        public List<Part> Parts => [part];
    }

    [Fact]
    public void The_walk_stops_before_the_next_member_at_any_depth()
    {
        using var source = new CancellationTokenSource();
        var read = new List<string>();
        var walker = new ObjectWalker(new WalkerOptions { Cancellation = source.Token });

        walker.Invoking(w => w.Walk(new Whole(new Part(read, source.Cancel)))).Should().Throw<OperationCanceledException>();

        read.Should().Equal("First");
    }

    [Fact]
    public void A_member_that_throws_a_cancellation_of_its_own_is_an_error_value()
    {
        var node = new ObjectWalker().Walk(new Part([], () => throw new OperationCanceledException()));

        node.Members!["First"].Kind.Should().Be(ValueKinds.Error);
        node.Members["Second"].AsInteger.Should().Be(2);
    }

    /// <summary>A full disk must not cost one element after another and end in a list of them (issue 20).</summary>
    [Fact]
    public void A_failed_temporary_file_and_a_stop_end_the_capture_and_another_error_does_not()
    {
        using var source = new CancellationTokenSource();
        var token = source.Token;

        CaptureLimit.EndsCapture(new SpoolFileException("full", new IOException()), token).Should().BeTrue();
        CaptureLimit.EndsCapture(new IOException(), token).Should().BeFalse();
        CaptureLimit.EndsCapture(new OperationCanceledException(), token).Should().BeFalse("nobody stopped the capture");

        source.Cancel();
        CaptureLimit.EndsCapture(new OperationCanceledException(), token).Should().BeTrue();
        CaptureLimit.IsStop(new SpoolFileException("full", new IOException()), token).Should().BeFalse("it is a failure to report");
    }

    /// <summary>The harness looks for this name, and runs a type without it unprotected or not at all.</summary>
    [Fact]
    public void The_marker_has_the_name_that_the_harness_looks_for()
    {
        typeof(RvtDevHarness.HarnessQueryAttribute).FullName.Should().Be("RvtDevHarness.HarnessQueryAttribute");
    }
}
