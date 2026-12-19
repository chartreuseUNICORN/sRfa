using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using sRvt.Identity;

namespace sRvt.Compose.Revit;

/// <summary>
/// Composes the levels of a capture into new documents and checks what happened, also when one of them
/// fails. It only changes documents it made itself, and closes them without saving.
/// </summary>
/// <remarks>
/// A value that does not read back is listed and counted but is not a failure of the check, except a
/// level's name, elevation and type, which are read here directly and not through the code that is
/// being checked. A level that could not be read back at all is a failure.
/// </remarks>
public sealed class ComposeCheck
{
    private const double ToleranceFeet = 1e-6;

    private readonly Application _application;
    private readonly DocumentCapture _source;
    private readonly List<string> _keys;
    private readonly StringBuilder _details = new();
    private readonly List<string> _problems = new();
    private ComposeResult? _first;

    private ComposeCheck(Application application, DocumentCapture source)
    {
        _application = application;
        _source = source;
        _keys = source.Nodes.Where(n => n.Value.Class == typeof(Level).FullName && n.Value.Stub != true)
            .Select(n => n.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    public bool Passed => _problems.Count == 0;

    /// <summary>The first line starts with PASS or FAIL.</summary>
    public string Report
    {
        get
        {
            var text = new StringBuilder();
            text.AppendLine(CheckSummary.Headline(Passed, $"compose {_keys.Count} level(s) into new documents, Revit {_application.VersionBuild}", _first));
            foreach (var problem in _problems)
                text.AppendLine("  problem: " + problem);
            // Another add-in may have loaded its own copy first.
            foreach (var type in new[] { typeof(DocumentCapture), typeof(Composer), typeof(ComposeCheck) })
                text.AppendLine("  loaded: " + type.Assembly.Location);
            return text.Append(_details).ToString();
        }
    }

    /// <summary>Never throws for what goes wrong in a phase: that is a problem in the report.</summary>
    public static ComposeCheck Run(Application application, DocumentCapture source)
    {
        var check = new ComposeCheck(application, source);
        if (check._keys.Count == 0)
        {
            check._problems.Add("the capture has no levels in full; one taken before levels had a root holds only stubs");
            return check;
        }

        var created = new List<string>();
        check.InNewDocument("compose, then again with the remap", document => created = check.ComposeTwice(document));
        if (created.Count < 2)
        {
            check._problems.Add($"{created.Count} level(s) were created, but the failure phases need two; use a capture with more levels");
            return check;
        }

        check.InNewDocument("one level fails", document => check.PlantFailure(document, created, allOrNothing: false));
        check.InNewDocument("one level fails, all or nothing", document => check.PlantFailure(document, created, allOrNothing: true));
        return check;
    }

    private void InNewDocument(string phase, Action<Document> work)
    {
        _details.AppendLine().AppendLine("== " + phase);
        Document? document = null;
        try
        {
            // The unit system only decides what is shown: values are in feet in either.
            document = _application.NewProjectDocument(UnitSystem.Metric);
            _details.AppendLine("  levels before: " + Describe(Levels(document)));
            work(document);
            _details.AppendLine("  levels after: " + Describe(Levels(document)));
        }
        catch (Exception exception)
        {
            _problems.Add($"{phase}: {exception.GetType().Name}: {exception.Message}");
            _details.AppendLine(exception.ToString());
        }
        finally
        {
            try
            {
                if (document is not null && !document.Close(false))
                    _problems.Add($"{phase}: the new document was not closed");
            }
            catch (Exception exception)
            {
                _problems.Add($"{phase}: the new document was not closed: {exception.Message}");
            }
        }
    }

    /// <returns>The source keys of the levels that were created.</returns>
    private List<string> ComposeTwice(Document document)
    {
        var before = Levels(document).Count;
        var first = Composer.Compose(new ComposeRequest(_source, _keys), new DocumentExecutor(document));
        _first = first;
        Write("first", first);

        var created = Created(first);
        foreach (var entry in first.Entries.Where(e => e.Outcome == ComposeOutcome.NotCreated))
            _problems.Add($"'{entry.Name}' was not created: {entry.Reason}");
        Expect(!first.RolledBack, "the first run was undone");
        Expect(Levels(document).Count == before + created.Count, "the document does not hold one more level for each one created");
        foreach (var entry in first.Entries.Where(e => created.Contains(e.SourceKey)))
            CheckLevel(document, entry);

        var between = Levels(document).Count;
        var second = Composer.Compose(new ComposeRequest(_source, _keys) { Earlier = first.Remap }, new DocumentExecutor(document));
        Write("second", second);
        Expect(second.Entries.All(e => e.Outcome == ComposeOutcome.Reused), "the second run did not reuse every level");
        Expect(Levels(document).Count == between, "the second run changed the number of levels");
        return created;
    }

    private void PlantFailure(Document document, List<string> created, bool allOrNothing)
    {
        var (failing, warned) = (created[0], created[1]);
        var before = Levels(document);
        var result = Composer.Compose(new ComposeRequest(_source, _keys) { AllOrNothing = allOrNothing },
            new PlantingExecutor(document, failing, warned));
        Write("planted", result);

        var failed = result.Entries.Single(e => e.SourceKey == failing);
        Expect(failed.Outcome == ComposeOutcome.NotCreated, "the level with the planted error was kept");
        Expect(failed.Reason?.Contains("Revit undid it") == true, "the planted error is not the reason given");
        Expect(result.RolledBack == allOrNothing, allOrNothing ? "the run was not undone" : "the whole run was undone");

        if (allOrNothing)
        {
            Expect(Describe(Levels(document)) == Describe(before), "the undone run left a change in the levels");
            return;
        }

        var kept = Created(result);
        Expect(kept.SequenceEqual(created.Where(k => k != failing)), "not exactly the other levels were created");
        Expect(Levels(document).Count == before.Count + kept.Count, "the document does not hold one more level for each one kept");
        Expect(result.Entries.Single(e => e.SourceKey == warned).Warnings.Count > 0, "the planted warning is not in the result");
        foreach (var entry in result.Entries.Where(e => kept.Contains(e.SourceKey)))
            CheckLevel(document, entry);
    }

    private void CheckLevel(Document document, ComposeEntry entry)
    {
        var wanted = _source.Nodes[entry.SourceKey];
        if (document.GetElement(entry.TargetId) is not Level level)
        {
            _problems.Add($"'{entry.Name}' was reported as created, but its id finds no level");
            return;
        }

        Expect(level.Name == wanted.Name, $"'{wanted.Name}' is called '{level.Name}'");
        var elevation = wanted.Members.TryGetValue("Elevation", out var value) ? value.AsDouble : null;
        Expect(elevation is { } feet && Math.Abs(level.Elevation - feet) <= ToleranceFeet,
            $"'{wanted.Name}' is at {Number(level.Elevation)} ft instead of {(elevation is { } e ? Number(e) : "an unrecorded height")}");

        var type = wanted.Members.TryGetValue("GetTypeId", out var typeId) && typeId.Ref is { } key && _source.Nodes.TryGetValue(key, out var node) ? node.Name : null;
        Expect(type is not null, $"the capture does not name the type of '{wanted.Name}'");
        using var collector = new FilteredElementCollector(document);
        // A type the document lacks is an unmet reference, which is listed.
        if (type is not null && collector.OfClass(typeof(LevelType)).Any(t => t.Name == type))
        {
            var actual = document.GetElement(level.GetTypeId())?.Name;
            Expect(actual == type, $"'{wanted.Name}' has type '{actual}' although the document has '{type}'");
        }

        GC.KeepAlive(level);
    }

    private static List<string> Created(ComposeResult result) => result.Entries
        .Where(e => e.Chosen && e.Outcome is ComposeOutcome.Created or ComposeOutcome.CreatedWithDifferences)
        .Select(e => e.SourceKey).ToList();

    private static List<(string Name, double Elevation)> Levels(Document document)
    {
        using var collector = new FilteredElementCollector(document);
        return collector.OfClass(typeof(Level)).Cast<Level>().Select(l => (l.Name, l.Elevation))
            .OrderBy(l => l.Elevation).ThenBy(l => l.Name, StringComparer.Ordinal).ToList();
    }

    private static string Describe(List<(string Name, double Elevation)> levels) =>
        levels.Count == 0 ? "none" : string.Join(", ", levels.Select(l => $"'{l.Name}' {Number(l.Elevation)} ft"));

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private void Expect(bool holds, string problem)
    {
        if (!holds) _problems.Add(problem);
    }

    private void Write(string run, ComposeResult result)
    {
        _problems.AddRange(CheckSummary.Unchecked(result).Select(p => $"{run} run: {p}"));
        _details.AppendLine($"  {run} run{(result.RolledBack ? " (undone)" : "")}:");
        foreach (var entry in result.Entries)
        {
            _details.AppendLine($"    {entry.Outcome}: {entry.Class} '{entry.Name}' {entry.SourceKey} -> {entry.TargetId ?? "nothing"}"
                                + (entry.Reason is null ? "" : $"; {entry.Reason}"));
            foreach (var difference in entry.Differences)
                _details.AppendLine($"      difference {difference.Path}: {difference.Expected ?? "nothing"} -> {difference.Actual ?? "nothing"}");
            foreach (var unmet in entry.UnmetReferences)
                _details.AppendLine($"      unmet {unmet.Path}: {unmet.SourceKey}: {unmet.Reason}");
            foreach (var limitation in entry.Limitations)
                _details.AppendLine($"      never restored: {limitation}");
            foreach (var warning in entry.Warnings)
                _details.AppendLine($"      warning: {warning}");
        }
    }

    /// <summary>
    /// Has Revit itself report an error for one object and a warning for another, so that the way
    /// real ones take is checked: no dialog, the one undone, the other told.
    /// </summary>
    private sealed class PlantingExecutor : IComposeExecutor
    {
        private readonly Document _document;
        private readonly string _failing;
        private readonly string _warned;
        private readonly DocumentExecutor _inner;

        public PlantingExecutor(Document document, string failing, string warned)
        {
            _document = document;
            _failing = failing;
            _warned = warned;
            _inner = new DocumentExecutor(document);
        }

        public ITargetIndex Target => _inner.Target;

        public IEnumerable<string> NamesInUse(string className) => _inner.NamesInUse(className);

        public IComposeScope BeginRun() => _inner.BeginRun();

        public IObjectScope BeginObject(string sourceKey) => _inner.BeginObject(sourceKey);

        public CreatedObject Create(ComposeStep step) => _inner.Create(step);

        public void Configure(ComposeStep step, string targetId)
        {
            _inner.Configure(step, targetId);
            if (step.SourceKey == _failing) Post(BuiltInFailures.GeneralFailures.GenericError);
            if (step.SourceKey == _warned) Post(BuiltInFailures.GeneralFailures.GenericWarning);
        }

        public Node ReadBack(string targetId) => _inner.ReadBack(targetId);

        private void Post(FailureDefinitionId id)
        {
            using var message = new FailureMessage(id);
            _document.PostFailure(message);
        }
    }
}
