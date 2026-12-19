using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Identity;

namespace sRvt.Compose;

/// <summary>Carries out a plan. See the remarks on <see cref="IComposeExecutor"/> for why it may take several passes.</summary>
internal sealed class ComposeRun(ComposePlan plan, IComposeExecutor executor, bool allOrNothing)
{
    /// <summary>Why each object failed. An object in it is not tried in the next pass.</summary>
    private readonly Dictionary<string, string> _failures = new(StringComparer.Ordinal);

    private readonly Dictionary<string, List<UnmetReference>> _missingNeeds = new(StringComparer.Ordinal);

    /// <summary>What one pass made and found out.</summary>
    private sealed class Pass(RemapTable remap)
    {
        public RemapTable Remap { get; } = remap;

        /// <summary>Source keys of the objects that were created or updated.</summary>
        public HashSet<string> Changed { get; } = new(StringComparer.Ordinal);

        /// <summary>Source keys of the objects that were made by duplicating another.</summary>
        public HashSet<string> Duplicated { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Companions { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Node> Written { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<UnmetReference>> Unmet { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<ValueDifference>> Differences { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, List<string>> Warnings { get; } = new(StringComparer.Ordinal);

        /// <summary>Source keys of the objects that failed because they could not be configured.</summary>
        public HashSet<string> NotConfigured { get; } = new(StringComparer.Ordinal);

        /// <summary>What went wrong with an object that exists all the same.</summary>
        public Dictionary<string, string> Problems { get; } = new(StringComparer.Ordinal);
    }

    private bool MustStop => allOrNothing && _failures.Count > 0;

    public ComposeResult Execute()
    {
        foreach (var item in plan.Items.Values.Where(i => i.Reported && i.Action == PlanAction.Fail))
            _failures[item.Key] = item.Reason ?? "it could not be matched";

        while (true)
        {
            SpreadFailures();
            if (MustStop) return Undone();

            var known = new HashSet<string>(_failures.Keys, StringComparer.Ordinal);
            var pass = new Pass(Existing());
            if (plan.Order.All(i => _failures.ContainsKey(i.Key))) return Result(pass, rolledBack: false);

            var run = executor.BeginRun();
            var open = true;
            try
            {
                CreateAll(pass);
                ConfigureAll(pass);
                SpreadFailures();
                if (MustStop) return Undone();
                if (pass.Changed.Any(_failures.ContainsKey))
                {
                    ForgetConsequences(pass, known);
                    continue;
                }

                ReadBackAll(pass);
                open = false;
                return Attempt(run.Commit) is { } reason
                    ? Undone($"the run could not be committed: {reason}")
                    : Result(pass, rolledBack: false);
            }
            finally
            {
                if (open) run.RollBack();
            }
        }
    }

    /// <summary>
    /// An object may have been refused because of one that is now undone, such as one of the same
    /// name. So only failures to configure are kept, of which there is at least one: the passes end.
    /// </summary>
    private void ForgetConsequences(Pass pass, HashSet<string> known)
    {
        if (!pass.Changed.Any(pass.NotConfigured.Contains)) return;
        foreach (var key in _failures.Keys.Where(k => !known.Contains(k) && !pass.NotConfigured.Contains(k)).ToList())
        {
            _failures.Remove(key);
            _missingNeeds.Remove(key);
        }
    }

    /// <summary>
    /// Fails what needs a failed object to be created, and then each dependency that no chosen
    /// object pulls in any more, so that it is not left in the target without a use.
    /// </summary>
    private void SpreadFailures()
    {
        if (MustStop) return;
        foreach (var item in plan.Order.Where(i => i.IsNew && !_failures.ContainsKey(i.Key)))
            HasNeeds(item);
        if (MustStop) return;

        var reached = new HashSet<string>(plan.Items.Values.Where(i => i.Chosen).Select(i => i.Key), StringComparer.Ordinal);
        var unread = new Queue<string>(reached);
        while (unread.Count > 0)
        {
            var key = unread.Dequeue();
            if (_failures.ContainsKey(key) || plan.Items[key].Action == PlanAction.Fail) continue;
            foreach (var used in plan.Items[key].Uses.Where(reached.Add))
                unread.Enqueue(used);
        }

        foreach (var item in plan.Order.Where(i => !reached.Contains(i.Key) && !_failures.ContainsKey(i.Key)))
            _failures[item.Key] = "nothing that was created or updated refers to it";
    }

    /// <summary>Whether everything it needs to be created is there or, coming earlier in the order, will be.</summary>
    private bool HasNeeds(PlanItem item)
    {
        var missing = item.Needs.Where(n => n.Raw || !WillExist(plan.Items[n.Target])).Select(n => Unmet(n.Path, n.Target)).ToList();
        if (missing.Count == 0) return true;

        _failures[item.Key] = $"it needs '{missing[0].SourceKey}': {missing[0].Reason}";
        _missingNeeds[item.Key] = missing.Where(m => m.Path.Length > 0).ToList();
        return false;
    }

    private bool WillExist(PlanItem item) => item.TargetId is not null || (item.IsNew && !_failures.ContainsKey(item.Key));

    private void CreateAll(Pass pass)
    {
        foreach (var item in plan.Order.Where(i => i.IsNew))
        {
            if (MustStop) return;
            if (_failures.ContainsKey(item.Key) || !HasNeeds(item)) continue;

            if (item.Action == PlanAction.Follow)
            {
                if (pass.Companions.TryGetValue(item.Key, out var id))
                    Made(item, id, pass);
                else
                    _failures[item.Key] = $"'{item.Owner}' was created without it";
            }
            else
            {
                Create(item, pass);
            }
        }
    }

    private void Create(PlanItem item, Pass pass)
    {
        CreatedObject? created = null;
        var reason = InScope(item.Key, pass, () =>
        {
            created = executor.Create(Step(item, pass, (_, _) => { }));
            if (string.IsNullOrEmpty(created?.TargetId))
                throw new InvalidOperationException("the executor gave no id for the new object");
        });

        if (reason is not null)
        {
            _failures[item.Key] = reason;
            return;
        }

        Made(item, created!.TargetId, pass);
        if (created.Duplicated) pass.Duplicated.Add(item.Key);
        foreach (var companion in created.Companions ?? new Dictionary<string, string>())
            pass.Companions[companion.Key] = companion.Value;
    }

    private static void Made(PlanItem item, string id, Pass pass)
    {
        pass.Remap.Add(item.Key, id);
        pass.Changed.Add(item.Key);
    }

    private void ConfigureAll(Pass pass)
    {
        foreach (var item in plan.ConfigureOrder.Concat(plan.ConfigureAgain).Where(i => i.HasValues))
        {
            if (MustStop) return;
            if (_failures.ContainsKey(item.Key)) continue;

            var unmet = pass.Unmet[item.Key] = new List<UnmetReference>();
            var step = Step(item, pass, (path, target) => unmet.Add(Unmet(path, target)));
            pass.Written[item.Key] = step.Node;

            if (InScope(item.Key, pass, () => executor.Configure(step, TargetId(pass, item)!)) is not { } reason)
            {
                if (!item.IsNew) pass.Changed.Add(item.Key);
            }
            else if (item.Action == PlanAction.Follow)
            {
                // It exists as long as its owner does, so there is nothing to gain from another pass.
                pass.Problems[item.Key] = $"it could not be configured: {reason}";
            }
            else
            {
                _failures[item.Key] = reason;
                pass.NotConfigured.Add(item.Key);
            }
        }
    }

    private void ReadBackAll(Pass pass)
    {
        foreach (var item in plan.Order.Where(i => i.HasValues && !_failures.ContainsKey(i.Key)))
        {
            var reason = Attempt(() =>
            {
                var actual = executor.ReadBack(TargetId(pass, item)!);
                var found = ReadBackComparison.Compare(pass.Written[item.Key], actual, item.Node!.Name);
                if (pass.Duplicated.Contains(item.Key))
                    found.AddRange(ReadBackComparison.LeftOver(pass.Written[item.Key], item.Support!.Comparable(actual)));
                pass.Differences[item.Key] = found;
            });
            if (reason is null) continue;

            reason = $"it could not be read back: {reason}";
            pass.Problems[item.Key] = pass.Problems.TryGetValue(item.Key, out var other) ? $"{other}; {reason}" : reason;
        }
    }

    private ComposeStep Step(PlanItem item, Pass pass, Action<string, string> unmet)
    {
        var node = NodeRefs.Portable(item.Values, pass.Remap, key => Usable(pass, key), unmet);

        // A graphics style has the name of its category, so it is renamed with it.
        if ((item.Owner is null ? item : plan.Items[item.Owner]).NewName is { } name)
        {
            node.Name = name;
            if (node.Members.ContainsKey("Name"))
                node.Members["Name"] = ValueNode.FromString(name);

            // An object that the element holds can carry the name too, as a line pattern does.
            // Portable copied the members of every object, so the capture is not changed.
            foreach (var held in node.Members.Values.Where(v => v.Kind == ValueKinds.Object && v.Members is not null))
            {
                if (held.Members!.TryGetValue("Name", out var text) && text.AsString is { } old && old == item.Node!.Name)
                    held.Members["Name"] = ValueNode.FromString(name);
            }
        }

        return new ComposeStep(item.Key, item.Node!, node);
    }

    /// <returns>Null, or why the work failed and was undone.</returns>
    private string? InScope(string key, Pass pass, Action work)
    {
        var scope = executor.BeginObject(key);
        if (Attempt(work) is { } failure)
        {
            scope.RollBack();
            return failure;
        }

        if (Attempt(scope.Commit) is { } reason) return reason;

        if (!pass.Warnings.TryGetValue(key, out var warnings))
            pass.Warnings[key] = warnings = new List<string>();
        warnings.AddRange(scope.Warnings.Where(w => !warnings.Contains(w)).ToList());
        return null;
    }

    /// <returns>Null, or what went wrong.</returns>
    private static string? Attempt(Action work)
    {
        try
        {
            work();
            return null;
        }
        catch (Exception exception) when (exception is not ComposeUndoException)
        {
            return $"{exception.GetType().Name}: {exception.Message}";
        }
    }

    private bool Usable(Pass pass, string key) =>
        plan.Items.TryGetValue(key, out var item) && TargetId(pass, item) is not null;

    private static string? TargetId(Pass pass, PlanItem item) =>
        pass.Remap.TryGet(item.Key, out var id) ? id : item.TargetId;

    private UnmetReference Unmet(string path, string target)
    {
        if (!plan.Items.TryGetValue(target, out var item))
            return new UnmetReference(path, target, "the capture could not resolve this id", Array.Empty<string>());

        return new UnmetReference(path, target,
            item.Reported ? "it was not created; see its own entry" : item.Reason ?? "it has no match in the target", item.Candidates);
    }

    /// <summary>The objects the target had before the run. A built-in stands for itself and needs no entry.</summary>
    private RemapTable Existing()
    {
        var remap = new RemapTable();
        foreach (var item in plan.Items.Values)
        {
            if (item.TargetId is not null && !(item.TargetId == item.Key && BuiltInRefs.IsBuiltIn(item.Key)))
                remap.Add(item.Key, item.TargetId);
        }

        return remap;
    }

    private ComposeResult Undone(string? reason = null)
    {
        reason ??= $"everything was undone, because '{_failures.Keys.OrderBy(k => k, StringComparer.Ordinal).First()}' failed";
        foreach (var item in plan.Order)
        {
            if (!_failures.ContainsKey(item.Key))
                _failures[item.Key] = reason;
        }

        return Result(new Pass(Existing()), rolledBack: true);
    }

    private ComposeResult Result(Pass pass, bool rolledBack)
    {
        var entries = plan.Items.Values
            .Where(i => i.Reported)
            .OrderBy(i => i.Key, StringComparer.Ordinal)
            .Select(i => Entry(i, pass))
            .ToList();

        foreach (var earlier in plan.EarlierEntries)
        {
            if (!pass.Remap.TryGet(earlier.Key, out _))
                pass.Remap.Add(earlier.Key, earlier.Value);
        }

        return new ComposeResult(entries, pass.Remap, rolledBack);
    }

    private ComposeEntry Entry(PlanItem item, Pass pass)
    {
        var failed = _failures.TryGetValue(item.Key, out var failure);
        var unmet = Found(failed ? _missingNeeds : pass.Unmet, item.Key);
        var differences = Found(pass.Differences, item.Key);
        pass.Problems.TryGetValue(item.Key, out var problem);

        var outcome = failed ? ComposeOutcome.NotCreated
            : item.Action == PlanAction.Use ? ComposeOutcome.Reused
            : item.Action == PlanAction.Update ? ComposeOutcome.Updated
            : unmet.Count + differences.Count > 0 || problem is not null ? ComposeOutcome.CreatedWithDifferences
            : ComposeOutcome.Created;

        var written = outcome is not (ComposeOutcome.NotCreated or ComposeOutcome.Reused);
        return new ComposeEntry(item.Key, item.Node?.Class, item.Node?.Name, item.Chosen, outcome,
            failed ? item.TargetId : TargetId(pass, item),
            written ? item.Support!.Limitations : Array.Empty<string>(),
            differences, unmet, item.Candidates,
            failed ? failure : problem ?? (item.IsNew ? null : item.Reason),
            failed ? Array.Empty<string>() : Found(pass.Warnings, item.Key));
    }

    private static IReadOnlyList<T> Found<T>(Dictionary<string, List<T>> lists, string key) =>
        lists.TryGetValue(key, out var list) ? list : Array.Empty<T>();
}
