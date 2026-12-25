using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using sRvt.Identity;
using sRvt.Reflection;

namespace sRvt.Compose.Revit;

/// <summary>
/// Composes the levels, level types, text note types, line styles and line patterns of a capture into
/// new documents and checks what happened, also when one of each fails. It only changes documents it made
/// itself, and closes them without saving.
/// </summary>
/// <remarks>
/// A value that does not read back is listed and counted but is not a failure of the check, except those
/// that are read here directly and not through the code that is being checked: a level's name, elevation
/// and type; the name and the writable built-in and shared parameters of a level type and a text note
/// type; a line style's weight, colour and pattern; the segments of a line pattern. An object that could
/// not be read back at all is a failure.
/// <para>
/// <b>Proof.</b> A kind that the source has must be proven, or the check fails: at least one new object
/// has the right values, and for a type or a line style one of them was wrong before it was set. To make
/// sure of that, each new document first gets other values in the type that will be duplicated.
/// </para>
/// <para>
/// <b>Objects that share a name</b> in the source do not count as proof, and one that is not created
/// because another has its name is listed as a limit and not as a problem.
/// </para>
/// </remarks>
public sealed class ComposeCheck
{
    private const double ToleranceFeet = 1e-6;

    // As in ComposeSupport.
    private const string LevelKind = "level";
    private const string LevelTypeKind = "level type";
    private const string LineStyleKind = "line style";
    private const string LinePatternKind = "line pattern";
    private const string TextTypeKind = "text note type";
    private static readonly string[] Kinds = { LevelKind, LevelTypeKind, TextTypeKind, LineStyleKind, LinePatternKind };
    private static readonly Dictionary<string, Type> DuplicatedKinds = new() { [LevelTypeKind] = typeof(LevelType), [TextTypeKind] = typeof(TextNoteType) };

    private readonly Application _application;
    private readonly DocumentCapture _source;
    private readonly Dictionary<string, string> _kinds = new(StringComparer.Ordinal);
    private readonly List<string> _keys;
    private readonly HashSet<string> _sharing;
    private readonly StringBuilder _details = new();
    private readonly List<string> _problems = new();
    private readonly List<string> _limits = new();
    private List<string> _created = new();
    private HashSet<string> _proven = new();
    private ComposeResult? _first;

    private ComposeCheck(Application application, DocumentCapture source)
    {
        _application = application;
        _source = source;
        foreach (var node in source.Nodes)
            _kinds[node.Key] = ComposeSupport.Of(node.Value).Kind;
        _keys = _kinds.Where(k => Kinds.Contains(k.Value) && source.Nodes[k.Key].Stub != true)
            .Select(k => k.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        _sharing = CheckSummary.SharingNames(_keys.Select(k => (k, _kinds[k], source.Nodes[k].Name)));
    }

    private List<KindCount> Counts => Kinds.Select(kind => new KindCount(kind,
        _kinds.Values.Count(k => k == kind), _keys.Count(k => KindOf(k) == kind),
        _created.Count(k => KindOf(k) == kind), _proven.Count(k => KindOf(k) == kind))).ToList();

    private string KindOf(string key) => _kinds.TryGetValue(key, out var kind) ? kind : "";

    public bool Passed => _problems.Count == 0;

    /// <summary>The first line starts with PASS or FAIL.</summary>
    public string Report
    {
        get
        {
            var text = new StringBuilder();
            text.AppendLine(CheckSummary.Headline(Passed, CheckSummary.Counts(Counts) + $" in a new document, Revit {_application.VersionBuild}", _first));
            foreach (var problem in _problems)
                text.AppendLine("  problem: " + problem);
            foreach (var limit in _limits)
                text.AppendLine("  limit: " + limit);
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
        if (check._keys.All(k => check.KindOf(k) != LevelKind))
        {
            check._problems.Add("the capture has no levels in full; one taken before levels had a root holds only stubs");
            return check;
        }

        foreach (var name in check._sharing.GroupBy(k => (Kind: check.KindOf(k), source.Nodes[k].Name)))
            check._limits.Add($"{name.Count()} of the source share the {name.Key.Kind} name '{name.Key.Name}', so they do not count as proof");

        check.InNewDocument("compose, then again with the remap", check.ComposeTwice);
        check._problems.AddRange(CheckSummary.NotProven(check.Counts));
        check.InNewDocument("only the levels, with what they refer to", check.ComposeWithDependencies);
        var levels = check._created.Where(k => check.KindOf(k) == LevelKind).ToList();
        if (levels.Count < 2)
        {
            check._problems.Add($"{levels.Count} level(s) were created, but the failure phases need two; use a capture with more levels");
            return check;
        }

        check.InNewDocument("one of each kind fails", document => check.PlantFailure(document, allOrNothing: false));
        check.InNewDocument("one level fails, all or nothing", document => check.PlantFailure(document, allOrNothing: true));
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
            GiveOtherValues(document);
            _details.AppendLine("  before:").Append(Describe(Contents(document)));
            work(document);
            _details.AppendLine("  after:").Append(Describe(Contents(document)));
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

    /// <summary>See the remarks on the class. What cannot be changed leaves the kind unproven, which is found later.</summary>
    private void GiveOtherValues(Document document)
    {
        foreach (var kind in DuplicatedKinds)
        {
            if (DocumentExecutor.FirstOfExactly(document, kind.Value) is not { } model) continue;

            var changed = new List<string>();
            var scope = new ObjectScope(document, "Compose check");
            var wanted = _keys.Where(k => KindOf(k) == kind.Key).SelectMany(k => _source.Nodes[k].Parameters)
                .Where(p => p.Value is { Kind: ValueKinds.Int or ValueKinds.Double }).GroupBy(p => (p.Kind, p.Key));
            foreach (var parameter in wanted)
            {
                if (Find(model, parameter.Key.Kind, parameter.Key.Key) is { IsReadOnly: false } target
                    && CheckSummary.Others(parameter.Select(p => p.Value!)).Any(v => Set(target, v)))
                    changed.Add(parameter.Key.Key!);
            }

            GC.KeepAlive(model);
            try
            {
                scope.Commit();
                _details.AppendLine($"  first gave the {kind.Key} to duplicate other values of: {(changed.Count == 0 ? "nothing" : string.Join(", ", changed))}");
            }
            catch (InvalidOperationException exception)
            {
                _details.AppendLine($"  could not give the {kind.Key} to duplicate other values: {exception.Message}");
            }
        }
    }

    private static bool Set(Parameter parameter, ValueNode value)
    {
        try
        {
            return parameter.StorageType switch
            {
                StorageType.Integer when value.AsInteger is { } number => parameter.Set(checked((int)number)),
                StorageType.Double when value.AsDouble is { } number => parameter.Set(number),
                _ => false
            };
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void ComposeTwice(Document document)
    {
        var before = Contents(document);
        var executor = new WatchingExecutor(document);
        var first = Composer.Compose(new ComposeRequest(_source, _keys), executor);
        _first = first;
        Write("first", first);

        _created = Created(first);
        ListNotCreated(first, "first");
        Expect(!first.RolledBack, "the first run was undone");
        CheckCounts("the first run", before, Contents(document), _created);
        _proven = CheckEach(document, first, executor);

        var between = Contents(document);
        var second = Composer.Compose(new ComposeRequest(_source, _keys) { Earlier = first.Remap }, new DocumentExecutor(document));
        Write("second", second);
        Expect(second.Entries.All(e => e.Outcome == ComposeOutcome.Reused || _sharing.Contains(e.SourceKey)), "the second run did not reuse everything");
        Expect(Describe(Contents(document)) == Describe(between), "the second run changed what the document holds");
    }

    private void ComposeWithDependencies(Document document)
    {
        var levels = _keys.Where(k => KindOf(k) == LevelKind).ToList();
        var before = Contents(document);
        var executor = new WatchingExecutor(document);
        var result = Composer.Compose(new ComposeRequest(_source, levels) { CreateDependencies = true }, executor);
        Write("dependencies", result);
        ListNotCreated(result, "dependencies");
        _problems.AddRange(CheckSummary.UnmetDependencies(result, KindOf, Kinds).Select(p => "dependencies run: " + p));
        CheckCounts("the dependencies run", before, Contents(document), Created(result));

        var types = Contents(document)[LevelTypeKind];
        foreach (var type in levels.Select(TypeOf).OfType<string>().Distinct())
            Expect(types.Contains(type), $"the level type '{type}' that a level refers to was not created with it");
        CheckEach(document, result, executor);
    }

    private void ListNotCreated(ComposeResult result, string run)
    {
        foreach (var (text, limit) in CheckSummary.NotCreated(result, KindOf, _sharing))
            (limit ? _limits : _problems).Add($"{run} run: {text}");
    }

    private void PlantFailure(Document document, bool allOrNothing)
    {
        var kinds = allOrNothing ? new[] { LevelKind } : Kinds;
        // Not one that shares its name: another would take its place.
        var candidates = _created.Where(k => !_sharing.Contains(k)).ToList();
        var failing = kinds.SelectMany(kind => candidates.Where(k => KindOf(k) == kind).Take(1)).ToList();
        var warned = kinds.SelectMany(kind => candidates.Where(k => KindOf(k) == kind).Skip(1).Take(1)).ToList();
        var executor = new WatchingExecutor(document, failing, warned);
        var before = Contents(document);
        var result = Composer.Compose(new ComposeRequest(_source, _keys) { AllOrNothing = allOrNothing }, executor);
        Write("planted", result);

        foreach (var failed in result.Entries.Where(e => failing.Contains(e.SourceKey)))
        {
            Expect(failed.Outcome == ComposeOutcome.NotCreated, $"the {KindOf(failed.SourceKey)} with the planted error was kept");
            Expect(failed.Reason?.Contains("Revit undid it") == true, $"the planted error is not the reason given for the {KindOf(failed.SourceKey)}");
        }

        Expect(result.RolledBack == allOrNothing, allOrNothing ? "the run was not undone" : "the whole run was undone");

        if (allOrNothing)
        {
            Expect(Describe(Contents(document)) == Describe(before), "the undone run left a change");
            return;
        }

        var kept = Created(result);
        Expect(kept.Where(k => !_sharing.Contains(k)).SequenceEqual(candidates.Where(k => !failing.Contains(k))), "not exactly the other objects were created");
        CheckCounts("the run with planted errors", before, Contents(document), kept);
        foreach (var entry in result.Entries.Where(e => warned.Contains(e.SourceKey)))
            Expect(entry.Warnings.Count > 0, $"the planted warning for the {KindOf(entry.SourceKey)} is not in the result");
        CheckEach(document, result, executor);
    }

    private void CheckCounts(string run, Dictionary<string, List<string>> before, Dictionary<string, List<string>> after, List<string> created)
    {
        foreach (var kind in Kinds)
        {
            Expect(after[kind].Count == before[kind].Count + created.Count(k => KindOf(k) == kind),
                $"after {run} the document does not hold one more {kind} for each one created");
        }
    }

    /// <returns>The source keys of those that are proven.</returns>
    private HashSet<string> CheckEach(Document document, ComposeResult result, WatchingExecutor executor)
    {
        var created = Created(result);
        var proven = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in result.Entries.Where(e => created.Contains(e.SourceKey)))
        {
            var wanted = _source.Nodes[entry.SourceKey];
            var problem = KindOf(entry.SourceKey) switch
            {
                LevelKind => CheckLevel(document, entry, wanted),
                LevelTypeKind or TextTypeKind => CheckType(document, entry, wanted, executor),
                LineStyleKind => CheckLineStyle(document, entry.SourceKey, wanted),
                _ => CheckLinePattern(document, entry, wanted)
            };
            if (problem is not null)
                _problems.Add($"{KindOf(entry.SourceKey)} '{wanted.Name}' {problem}");
            else if (!_sharing.Contains(entry.SourceKey) && (KindOf(entry.SourceKey) is LevelKind or LinePatternKind || executor.Differed(entry.TargetId!)))
                proven.Add(entry.SourceKey);
        }

        return proven;
    }

    private string? CheckLevel(Document document, ComposeEntry entry, Node wanted)
    {
        if (document.GetElement(entry.TargetId) is not Level level) return "was reported as created, but its id finds none";
        if (level.Name != wanted.Name) return $"is called '{level.Name}'";

        var elevation = Member(wanted, "Elevation")?.AsDouble;
        if (elevation is not { } feet || Math.Abs(level.Elevation - feet) > ToleranceFeet)
            return $"is at {Number(level.Elevation)} ft instead of {(elevation is { } e ? Number(e) : "an unrecorded height")}";
        if (TypeOf(entry.SourceKey) is not { } type) return "has a type that the capture does not name";

        // A type the document lacks is an unmet reference, which is listed.
        var actual = document.GetElement(level.GetTypeId())?.Name;
        GC.KeepAlive(level);
        return actual != type && Contents(document)[LevelTypeKind].Contains(type)
            ? $"has type '{actual}' although the document has '{type}'"
            : null;
    }

    private string? CheckType(Document document, ComposeEntry entry, Node wanted, WatchingExecutor executor)
    {
        if (document.GetElement(entry.TargetId) is not { } type || type.GetType() != DuplicatedKinds[KindOf(entry.SourceKey)])
            return "was reported as created, but its id finds none";
        if (type.Name != wanted.Name) return $"is called '{type.Name}'";

        var wrong = CheckSummary.Wrong(executor.Values(type)).ToList();
        GC.KeepAlive(type);
        return wrong.Count == 0 ? null : "has wrong values: " + string.Join("; ", wrong);
    }

    /// <summary>The built-in or shared parameter of this key. A project parameter has only its name, which need not be unique, so it is left to the read-back.</summary>
    private static Parameter? Find(Element element, string? kind, string? key) => kind switch
    {
        ParameterKinds.BuiltIn when Enum.TryParse<BuiltInParameter>(key, out var id) => element.get_Parameter(id),
        ParameterKinds.Shared when Guid.TryParse(key, out var guid) => element.get_Parameter(guid),
        _ => null
    };

    private static ValueNode Read(Document document, Parameter parameter, ValueNode wanted)
    {
        switch (parameter.StorageType)
        {
            case StorageType.Double:
                return ValueNode.FromDouble(parameter.AsDouble());
            case StorageType.Integer:
                return ValueNode.FromInteger(parameter.AsInteger());
            case StorageType.String:
                return parameter.AsString() is { } text ? ValueNode.FromString(text) : ValueNode.Null();
            default:
                var id = parameter.AsElementId();
                if (id == ElementId.InvalidElementId) return ValueNode.Null();
                return wanted.Ref is { } key && id == (DocumentExecutor.BuiltInLinePattern(key) ?? document.GetElement(key)?.Id)
                    ? wanted
                    : ValueNode.FromRef(document.GetElement(id)?.UniqueId ?? id.ToString());
        }
    }

    private string? CheckLineStyle(Document document, string key, Node wanted)
    {
        const GraphicsStyleType side = GraphicsStyleType.Projection;
        if (LineStyles(document).FirstOrDefault(c => c.Name == wanted.Name) is not { } style) return "was reported as created, but Lines has none of that name";

        if (style.GetGraphicsStyle(side) is null) return "has no graphics style";

        var weight = Projection(wanted, "GetLineWeight")?.AsInteger;
        if (style.GetLineWeight(side) != weight) return $"has weight {style.GetLineWeight(side)} instead of {weight}";

        var color = Member(wanted, "LineColor")?.Members;
        if (color is not null)
        {
            var expected = string.Join(" ", new[] { "Red", "Green", "Blue" }.Select(c => color.TryGetValue(c, out var part) ? part.AsInteger : null));
            var actual = $"{style.LineColor.Red} {style.LineColor.Green} {style.LineColor.Blue}";
            if (actual != expected) return $"has colour {actual} instead of {expected}";
        }

        var pattern = style.GetLinePatternId(side);
        GC.KeepAlive(style);
        if (PatternOf(key) is not { } reference) return null;
        if (reference == TargetKeys.SolidPattern)
            return pattern == LinePatternElement.GetSolidPatternId() ? null : "is not solid";

        // A pattern the document lacks is an unmet reference, which is listed.
        var name = _source.Nodes.TryGetValue(reference, out var node) ? node.Name : null;
        return name is not null && !_sharing.Contains(reference) && Contents(document)[LinePatternKind].Contains(name) && document.GetElement(pattern)?.Name != name
            ? $"does not have the pattern '{name}' although the document has it"
            : null;
    }

    private static string? CheckLinePattern(Document document, ComposeEntry entry, Node wanted)
    {
        if (document.GetElement(entry.TargetId) is not LinePatternElement element) return "was reported as created, but its id finds none";
        if (element.Name != wanted.Name) return $"is called '{element.Name}'";

        var expected = Member(wanted, "GetLinePattern")?.Members is { } held && held.TryGetValue("GetSegments", out var segments) ? segments.Items : null;
        using var pattern = element.GetLinePattern();
        var actual = pattern.GetSegments();
        GC.KeepAlive(element);
        if (expected?.Count != actual.Count) return $"has {actual.Count} segments instead of {expected?.Count}";

        for (var i = 0; i < actual.Count; i++)
        {
            var type = expected[i].Members?["Type"].AsString;
            var length = expected[i].Members?["Length"].AsDouble;
            var actualType = EnumNames.Canonical(actual[i].Type);
            if (actualType != type || length is not { } feet || Math.Abs(actual[i].Length - feet) > ToleranceFeet)
                return $"has {actualType} {Number(actual[i].Length)} ft as segment {i} instead of {type} {length}";
        }

        GC.KeepAlive(actual);
        return null;
    }

    private static ValueNode? Member(Node node, string name) => node.Members.TryGetValue(name, out var value) ? value : null;

    private static ValueNode? Projection(Node node, string member) =>
        Member(node, member)?.Entries is { } sides && sides.TryGetValue(nameof(GraphicsStyleType.Projection), out var value) ? value : null;

    private string? PatternOf(string lineStyle) => Projection(_source.Nodes[lineStyle], "GetLinePatternId")?.Ref;

    /// <summary>The name of a level's type.</summary>
    private string? TypeOf(string level) =>
        Member(_source.Nodes[level], "GetTypeId")?.Ref is { } key && _source.Nodes.TryGetValue(key, out var node) ? node.Name : null;

    /// <summary>Those of the kinds that are checked, chosen or not.</summary>
    private List<string> Created(ComposeResult result) => result.Entries
        .Where(e => Kinds.Contains(KindOf(e.SourceKey)) && e.Outcome is ComposeOutcome.Created or ComposeOutcome.CreatedWithDifferences)
        .Select(e => e.SourceKey).ToList();

    /// <summary>The names of what the document holds, by kind, each in ordinal order. A level comes with its elevation.</summary>
    private static Dictionary<string, List<string>> Contents(Document document) => new()
    {
        [LevelKind] = Names<Level>(document, l => $"{l.Name} {Number(l.Elevation)} ft"),
        [LevelTypeKind] = Names<LevelType>(document, t => t.Name),
        [TextTypeKind] = Names<TextNoteType>(document, t => t.Name),
        [LineStyleKind] = LineStyles(document).Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList(),
        [LinePatternKind] = Names<LinePatternElement>(document, p => p.Name)
    };

    private static List<string> Names<T>(Document document, Func<T, string> name)
    {
        using var collector = new FilteredElementCollector(document);
        return collector.OfClass(typeof(T)).Cast<T>().Select(name).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    private static List<Category> LineStyles(Document document) =>
        Held.Items<Category>(Category.GetCategory(document, BuiltInCategory.OST_Lines).SubCategories);

    private static string Describe(Dictionary<string, List<string>> contents) => string.Concat(contents.Select(k =>
        $"    {k.Value.Count} {k.Key}(s): {(k.Value.Count == 0 ? "none" : string.Join(", ", k.Value.Select(n => $"'{n}'")))}{Environment.NewLine}"));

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
    /// Keeps what each type and line style was like before it was set. And has Revit itself report an
    /// error for some objects and a warning for others, so that the way real ones take is checked: no
    /// dialog, the ones undone, the others told.
    /// </summary>
    private sealed class WatchingExecutor : IComposeExecutor
    {
        private readonly Document _document;
        private readonly List<string> _failing;
        private readonly List<string> _warned;
        private readonly DocumentExecutor _inner;

        /// <summary>By target id. <see cref="CheckedValue.After"/> is not filled in.</summary>
        private readonly Dictionary<string, List<CheckedValue>> _before = new(StringComparer.Ordinal);

        public WatchingExecutor(Document document, List<string>? failing = null, List<string>? warned = null)
        {
            _document = document;
            _failing = failing ?? new();
            _warned = warned ?? new();
            _inner = new DocumentExecutor(document);
        }

        public ITargetIndex Target => _inner.Target;

        public IEnumerable<string> NamesInUse(string className) => _inner.NamesInUse(className);

        public IComposeScope BeginRun() => _inner.BeginRun();

        public IObjectScope BeginObject(string sourceKey) => _inner.BeginObject(sourceKey);

        public CreatedObject Create(ComposeStep step) => _inner.Create(step);

        public void Configure(ComposeStep step, string targetId)
        {
            // The first time only: a cycle has an object configured twice.
            if (!_before.ContainsKey(targetId))
                _before[targetId] = Before(step, targetId);
            _inner.Configure(step, targetId);
            if (_failing.Contains(step.SourceKey)) Post(BuiltInFailures.GeneralFailures.GenericError);
            if (_warned.Contains(step.SourceKey)) Post(BuiltInFailures.GeneralFailures.GenericWarning);
        }

        public Node ReadBack(string targetId) => _inner.ReadBack(targetId);

        public bool Differed(string targetId) => _before.TryGetValue(targetId, out var values) && CheckSummary.Differed(values);

        /// <summary>The values of a type that could be set, as they were and as they are now.</summary>
        public List<CheckedValue> Values(Element type) =>
            _before[type.UniqueId].Select(v => v with { After = Current(type, v.Key.Split(new[] { ':' }, 2), v.Wanted) }).ToList();

        private List<CheckedValue> Before(ComposeStep step, string targetId)
        {
            var kind = ComposeSupport.Of(step.Source).Kind;
            if (kind == LineStyleKind)
            {
                var now = _inner.ReadBack(targetId);
                return new[] { "LineColor", "GetLineWeight", "GetLinePatternId" }.Where(step.Node.Members.ContainsKey)
                    .Select(m => new CheckedValue(m, step.Node.Members[m], Member(now, m), null)).ToList();
            }

            if (!DuplicatedKinds.ContainsKey(kind) || _document.GetElement(targetId) is not { } type) return new();

            var values = step.Node.Parameters.Where(p => p.Value is not null && Find(type, p.Kind, p.Key) is { IsReadOnly: false })
                .Select(p => new CheckedValue($"{p.Kind}:{p.Key}", p.Value!, Current(type, new[] { p.Kind!, p.Key! }, p.Value!), null)).ToList();
            GC.KeepAlive(type);
            return values;
        }

        private ValueNode? Current(Element type, string[] key, ValueNode wanted) =>
            Find(type, key[0], key[1]) is { } parameter ? Read(_document, parameter, wanted) : null;

        private void Post(FailureDefinitionId id)
        {
            using var message = new FailureMessage(id);
            _document.PostFailure(message);
        }
    }
}
