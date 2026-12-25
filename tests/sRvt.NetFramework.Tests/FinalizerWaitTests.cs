using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using Xunit;

namespace sRvt.NetFramework.Tests;

/// <summary>
/// That a capture's wait frees a blocked finalizer thread, in a .NET Framework process of its own: the block holds
/// for the whole process. See BlockedFinalizers in sRvt.NetFramework.Host.
/// </summary>
public class FinalizerWaitTests
{
    [Fact]
    public void One_dropped_COM_object_stops_all_finalizers_until_the_wait()
    {
        var folder = typeof(FinalizerWaitTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "HostFolder").Value!;
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(folder, "HostProgram.exe"), ["", "", "finalizers"])
        {
            RedirectStandardOutput = true,
            UseShellExecute = false
        })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        process.ExitCode.Should().Be(0, output);
        output.Should().StartWith("finalized without a wait: 0" + Environment.NewLine + "finalized with it: True" + Environment.NewLine)
            .And.MatchRegex("blocked finalizers: [1-9][0-9]* waits in ");
    }
}
