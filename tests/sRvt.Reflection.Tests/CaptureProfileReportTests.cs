using System;
using System.Diagnostics;
using System.Linq;
using sRvt.Capture.Project;
using sRvt.Geometry;

namespace sRvt.Reflection.Tests;

public class CaptureProfileReportTests
{
    private static readonly long Ms = Stopwatch.Frequency / 1000;

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1500, 1)]
    [InlineData(1501, 2)]
    [InlineData(28551, 20)]
    [InlineData(30000, 20)]
    [InlineData(30001, 21)]
    public void The_step_is_the_smallest_that_reads_no_more_than_the_target(int count, int step) =>
        ProfileSample.Step(count).Should().Be(step);

    [Theory]
    [InlineData(1)]
    [InlineData(1499)]
    [InlineData(1501)]
    [InlineData(28551)]
    [InlineData(100000)]
    public void The_sample_is_every_nth_from_the_first_and_near_the_target(int count)
    {
        var step = ProfileSample.Step(count);
        var taken = Enumerable.Range(0, count).Where(i => ProfileSample.Takes(i, step)).ToList();

        taken[0].Should().Be(0);
        taken.Zip(taken.Skip(1), (a, b) => b - a).All(gap => gap == step).Should().BeTrue();
        taken.Count.Should().BeLessOrEqualTo(ProfileSample.Target);
        if (count >= ProfileSample.Target)
            taken.Count.Should().BeGreaterThan(ProfileSample.Target / 2);
    }

    [Fact]
    public void The_report_has_both_passes_and_an_estimate_marked_as_one()
    {
        var report = new CaptureProfileReport
        {
            StartedUtc = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc),
            Elements = 28551,
            Step = 20,
            Sampled = 1428,
            FirstPassMs = 30_000,
            SecondPassTicks = 4_000 * Ms,
            TotalMs = 40_000
        };
        report.WithTest.Area("elements", 15_000 * Ms);
        report.WithTest.Area("geometry", 10_000 * Ms);
        report.WithTest.Class("Autodesk.Revit.DB.View", 15_000 * Ms);
        report.WithTest.Member(typeof(string), "Length", 3 * Ms);
        report.WithTest.Geometry.Element("Autodesk.Revit.DB.Wall", 9_000 * Ms);
        report.WithoutTest.Element("Autodesk.Revit.DB.Wall", 3_000 * Ms);

        var lines = report.ToText().Split(new[] { Environment.NewLine }, StringSplitOptions.None);

        lines.Should().ContainInOrder(
            "=== CAPTURE PROFILE ===",
            "result        : PASS",
            "started       : 2026-12-20 10:00:00 UTC",
            "document      : not modified (Document.IsModified the same before and after)",
            "sample        : one element in every 20 by ascending id (N = 20): 1428 of 28551 elements, types included",
            "scope         : every element in full (ScopeManifest.LoadWide), no capture file written",
            "elapsed ms    : first pass 30000, second pass 4000, total 40000",
            "failures      : 0",
            "--- ESTIMATE for the whole model: time of the sampled elements x N (N = 20); not a measurement ---",
            "         300 s     members: 15000 ms sampled x 20",
            "         180 s     geometry, rebuild test on: 9000 ms sampled x 20",
            "          60 s     geometry, rebuild test off: 3000 ms sampled x 20",
            "           6 s     rest of the first pass, measured once, not scaled",
            "         486 s     estimated capture, rebuild test on (members + geometry + rest)",
            "=== first pass: members and geometry of the sample, rebuild test on ===",
            "--- time by area ---",
            "--- slowest classes (first 25) ---",
            "--- slowest members (first 40) ---",
            "=== second pass: geometry of the sample again, rebuild test off, new reader ===",
            "--- time in geometry by stage (own time; a stage inside another is not in it) ---",
            "        4000 ms              100.0 %  other (not in a stage)");
    }

    [Fact]
    public void The_repeat_count_counts_elements_whose_fingerprint_came_before()
    {
        var report = new CaptureProfileReport();
        report.Repeats.Ran = true;
        foreach (var fingerprint in new[] { "a", null, "b", "a", "a", null, "c", "b" })
            report.Repeats.Add(fingerprint);
        report.Repeats.Ticks = 1_234 * Ms;

        report.ToText().Split(new[] { Environment.NewLine }, StringSplitOptions.None).Should().ContainInOrder(
            "=== third pass: repeated geometry over every element, direct Revit calls only ===",
            "           8     elements, types not included",
            "           6     elements with solids",
            "           3     distinct fingerprints (faces, edges, volume, area, face areas; symbol id of an instance)",
            "           3     elements with solids whose fingerprint an earlier element had",
            "        1234 ms  time of the pass");
    }

    [Fact]
    public void A_profile_that_changed_the_document_or_ran_out_of_time_fails_and_says_so()
    {
        var report = new CaptureProfileReport { ModifiedDocument = true, TimedOut = "the first pass" };

        var text = report.ToText();

        report.Passed.Should().BeFalse();
        text.Should().Contain("result        : FAIL; timed out in the first pass")
            .And.Contain("document      : MODIFIED: Document.IsModified changed during the profile")
            .And.Contain("  members: 0 of 0 elements read")
            .And.Contain("  not run");
    }

    [Fact]
    public void A_repeat_check_tells_a_different_node_from_different_shapes_with_the_same_node()
    {
        var check = new RepeatCheck { Ran = true };
        check.Add(null, null);
        check.Add("node\nshape a", "node\nshape a");
        check.Add("node\nshape a", "node\nshape b");
        check.Add("node\nshape a", "other node\nshape a");
        check.Add("node", null);

        (check.Elements, check.WithShapes, check.NodesDiffer, check.BytesDiffer).Should().Be((5, 4, 2, 1));
        check.Lines().Should().Contain(l => l.Contains("elements read both ways"));
        new RepeatCheck().Lines().Should().Equal("  not run (CaptureProfileCheckRepeatsCommand runs it)");
    }
}
