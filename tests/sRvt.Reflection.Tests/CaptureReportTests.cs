using System;
using System.IO;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

public class CaptureReportTests
{
    [Fact]
    public void An_aborted_run_names_the_files_that_are_not_its_own()
    {
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "srvt-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var started = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
            var (old, written, absent) = (Path.Combine(directory, "old.json"), Path.Combine(directory, "new.json"), Path.Combine(directory, "absent.json"));
            File.WriteAllText(old, "");
            File.WriteAllText(written, "");
            File.SetLastWriteTimeUtc(old, started.AddMinutes(-1));
            File.SetLastWriteTimeUtc(written, started.AddMinutes(1));

            var report = CaptureReport.Aborted("X", new InvalidOperationException("It broke."), started, old, written, absent);

            report.Should().StartWith("X ABORTED: System.InvalidOperationException: It broke.")
                .And.Contain(CaptureReport.EarlierFiles(started, old, written, absent)).And.Contain("NOT from this run: " + old)
                .And.NotContain(written).And.NotContain(absent);
            CaptureReport.EarlierFiles(started, written, absent).Should().EndWith("no file of one is left");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
