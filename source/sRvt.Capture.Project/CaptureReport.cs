using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace sRvt.Capture.Project;

/// <summary>What the report of a run that did not finish says. Revit-free.</summary>
internal static class CaptureReport
{
    /// <summary>One line that names the files this run did not write, so that nobody takes them for its result.</summary>
    /// <param name="startedUtc">When the run started. A file written before that is from an earlier run.</param>
    /// <param name="paths">Every file that a run writes.</param>
    public static string EarlierFiles(DateTime startedUtc, params string[] paths)
    {
        var earlier = paths.Where(p => File.Exists(p) && File.GetLastWriteTimeUtc(p) < startedUtc).ToList();
        return "earlier run   : " + (earlier.Count == 0 ? "no file of one is left" : "NOT from this run: " + string.Join(", ", earlier));
    }

    /// <summary>The report of a run that an exception ended.</summary>
    public static string Aborted(string title, Exception exception, DateTime startedUtc, params string[] paths) =>
        string.Join(Environment.NewLine, new List<string?>
        {
            title + " ABORTED: " + exception.GetType().FullName + ": " + exception.Message,
            EarlierFiles(startedUtc, paths),
            exception.StackTrace
        });
}
