using System.Collections.Generic;
using System.Linq;

namespace sRvt.Compose.Revit;

/// <summary>What <see cref="ComposeCheck"/> concludes from a result alone. Needs no Revit.</summary>
internal static class CheckSummary
{
    /// <summary>
    /// A problem for each object that was created but not read back, or not configured. Its list of
    /// differences is empty too, so without this it would look as good as a perfect one.
    /// </summary>
    public static IEnumerable<string> Unchecked(ComposeResult result) =>
        result.Entries
            .Where(e => e.Outcome is ComposeOutcome.Created or ComposeOutcome.CreatedWithDifferences && e.Reason is not null)
            .Select(e => $"'{e.Name}' was created but not checked in full: {e.Reason}");

    /// <summary>The first line of the report. It counts what was lost, so that PASS is not read as "nothing was".</summary>
    /// <param name="first">The first run, or null when there was none to count in.</param>
    public static string Headline(bool passed, string what, ComposeResult? first) =>
        $"{(passed ? "PASS" : "FAIL")}: {what}; " + (first is null
            ? "nothing was counted"
            : $"{first.Entries.Sum(e => e.Differences.Count)} difference(s) and {first.Entries.Sum(e => e.UnmetReferences.Count)} unmet reference(s) in the first run, listed below");
}
