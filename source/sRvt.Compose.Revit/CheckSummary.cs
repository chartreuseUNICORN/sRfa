using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace sRvt.Compose.Revit;

/// <param name="InSource">How many the source has, also those it holds only as stubs.</param>
/// <param name="Chosen">How many of them were to be composed.</param>
/// <param name="Proven">How many of those created have the right values, not all of them there before they were set.</param>
internal sealed record KindCount(string Kind, int InSource, int Chosen, int Created, int Proven);

/// <summary>A value that was to be set, as it was before and after. Null when it could not be read.</summary>
internal sealed record CheckedValue(string Key, ValueNode Wanted, ValueNode? Before, ValueNode? After);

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

    /// <summary>How many of each kind were created.</summary>
    public static string Counts(IEnumerable<KindCount> kinds) =>
        "created " + string.Join(", ", kinds.Select(k => k.InSource == 0
            ? $"no {k.Kind} (none in the source)"
            : $"{k.Created} of {k.Chosen} {k.Kind}(s){(k.Proven == 0 ? " (not proven)" : "")}"));

    /// <summary>A problem for each kind the source has that the run says nothing about.</summary>
    public static IEnumerable<string> NotProven(IEnumerable<KindCount> kinds) =>
        kinds.Where(k => k.InSource > 0 && k.Proven == 0).Select(k => $"{k.Kind} is not proven: " + (
            k.Chosen == 0 ? "the source holds only stubs of it"
            : k.Created == 0 ? "none was created; see whether the new document has them all, or they failed"
            : "none of those created has the right values after at least one was seen to change"));

    /// <summary>
    /// The keys of the objects that share their kind and name with another one. Revit may refuse a name
    /// that is in use, and then only one of them can be made.
    /// </summary>
    public static HashSet<string> SharingNames(IEnumerable<(string Key, string Kind, string? Name)> objects) =>
        new(objects.Where(o => !string.IsNullOrEmpty(o.Name))
            .GroupBy(o => o.Kind + "\n" + o.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).SelectMany(g => g).Select(o => o.Key), StringComparer.Ordinal);

    /// <summary>
    /// What was not created, and for each whether it is only a limit of the check: it shares its name
    /// with one that the target now has.
    /// </summary>
    /// <param name="sharing">From <see cref="SharingNames"/>.</param>
    public static IEnumerable<(string Text, bool Limit)> NotCreated(ComposeResult result, Func<string, string> kindOf, ISet<string> sharing) =>
        result.Entries.Where(e => e.Outcome == ComposeOutcome.NotCreated).Select(e => (
            $"{kindOf(e.SourceKey)} '{e.Name}' was not created: {e.Reason}",
            sharing.Contains(e.SourceKey) && result.Entries.Any(o => o.Outcome != ComposeOutcome.NotCreated
                && kindOf(o.SourceKey) == kindOf(e.SourceKey) && string.Equals(o.Name, e.Name, StringComparison.OrdinalIgnoreCase))));

    /// <summary>
    /// A problem for each reference to an object of these kinds that was left unmet although the run was
    /// to create dependencies. One with an entry of its own is left to <see cref="NotCreated"/>.
    /// </summary>
    public static IEnumerable<string> UnmetDependencies(ComposeResult result, Func<string, string> kindOf, ICollection<string> kinds) =>
        result.Entries.SelectMany(e => e.UnmetReferences
            .Where(u => kinds.Contains(kindOf(u.SourceKey)) && result.Entries.All(o => o.SourceKey != u.SourceKey))
            .Select(u => $"'{e.Name}' refers to a {kindOf(u.SourceKey)} that was not created: {u.Reason}"));

    /// <summary>Whether at least one value had to change, so that a setter that does nothing would show.</summary>
    public static bool Differed(IEnumerable<CheckedValue> values) => values.Any(v => !Equal(v.Wanted, v.Before));

    /// <summary>Each value that is not as wanted in the end.</summary>
    public static IEnumerable<string> Wrong(IEnumerable<CheckedValue> values) =>
        values.Where(v => !Equal(v.Wanted, v.After)).Select(v => $"{v.Key} is {Text(v.After)} instead of {Text(v.Wanted)}");

    /// <summary>
    /// Values to try in the type that will be duplicated, so that the duplicate starts out wrong: each
    /// differs from all that the source has. What a parameter allows is not known here, so there are several.
    /// </summary>
    public static IEnumerable<ValueNode> Others(IEnumerable<ValueNode> wanted)
    {
        var values = wanted.ToList();
        var integers = values.Select(v => v.AsInteger).OfType<long>().ToList();
        foreach (var number in integers.SelectMany(i => new[] { i - 1, i + 1 }).Where(i => i >= 0 && !integers.Contains(i)).Distinct().OrderBy(i => i))
            yield return ValueNode.FromInteger(number);

        var doubles = values.Select(v => v.AsDouble).OfType<double>().ToList();
        if (doubles.Count == 0) yield break;
        yield return ValueNode.FromDouble(doubles.Max() > 0 ? doubles.Max() * 1.5 : 0.01);
        if (doubles.Min() > 0) yield return ValueNode.FromDouble(doubles.Min() / 2);
    }

    /// <summary>
    /// A number that Revit returns may be off in the last bits, and a text without a value is set to an
    /// empty one. The read-back lists both; neither is wrong.
    /// </summary>
    private static bool Equal(ValueNode wanted, ValueNode? actual) =>
        (wanted.Kind == ValueKinds.Null && actual is { Kind: ValueKinds.String, AsString: "" })
        || (wanted.AsDouble is { } a && actual?.AsDouble is { } b ? Math.Abs(a - b) <= 1e-9 : ReadBackComparison.Same(wanted, actual));

    private static string Text(ValueNode? value) =>
        value is null ? "missing" : value.AsDouble?.ToString("R", CultureInfo.InvariantCulture)
            ?? value.AsInteger?.ToString(CultureInfo.InvariantCulture) ?? value.Ref ?? value.AsString ?? "empty";

    /// <summary>The first line of the report. It counts what was lost, so that PASS is not read as "nothing was".</summary>
    /// <param name="first">The first run, or null when there was none to count in.</param>
    public static string Headline(bool passed, string what, ComposeResult? first) =>
        $"{(passed ? "PASS" : "FAIL")}: {what}; " + (first is null
            ? "nothing was counted"
            : $"{first.Entries.Sum(e => e.Differences.Count)} difference(s) and {first.Entries.Sum(e => e.UnmetReferences.Count)} unmet reference(s) in the first run, listed below");
}
