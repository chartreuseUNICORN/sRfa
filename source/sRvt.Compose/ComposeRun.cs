using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Identity;

namespace sRvt.Compose;

/// <summary>Carries out a plan. See the remarks on <see cref="IComposeExecutor"/> for why it may take several passes.</summary>
internal sealed class ComposeRun(ComposePlan plan, IComposeExecutor executor, bool allOrNothing)
{
    /// <summary>Why each object failed. Kept between passes: what failed once is not tried again.</summary>
    private readonly Dictionary<string, string> _failures = new(StringComparer.Ordinal);

    private readonly Dictionary<string, List<UnmetReference>> _missingNeeds = new(StringComparer.Ordinal);

    /// <summary>What one pass made and found out.</summary>
    private sealed class Pass(RemapTable remap)
    {
        public RemapTable Remap { get; } = remap;
        public Dictionary<string, string> Companions { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Node> Written { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<UnmetReference>> Unmet { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<ValueDifference>> Differences { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Unread { get; } = new(StringComparer.Ordinal);
    }

    private bool MustStop => allOrNothing && _failures.Count > 0;

    public ComposeResult Execute()
    {
        foreach (var item in plan.Items.Values.Where(i => i.Reported && i.Action == PlanAction.Fail))
            _failures[item.Key] = item.Reason ?? "it could not be matched";

        if (MustStop) return Undone();
        if (plan.Order.Count == 0) return Result(new Pass(Existing()), rolledBack: false);

        while (true)
        {
            var pass = new Pass(Existing());
            var run = executor.BeginRun();
            var open = true;
            try
            {
                CreateAll(pass);
                var complete = ConfigureAll(pass);
                if (MustStop) return Undone();
                if (!complete) continue;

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

    private void CreateAll(Pass pass)
    {
        foreach (var item in plan.Order.Where(i => i.IsNew))
        {
            if (MustStop) return;
            if (_failures.ContainsKey(item.Key)) continue;

            var missing = item.Needs.Where(n => !Usable(pass, n.Target)).Select(n => Unmet(n.Path, n.Target)).ToList();
            if (missing.Count > 0)
            {
                _failures[item.Key] = $"it needs '{missing[0].SourceKey}': {missing[0].Reason}";
                _missingNeeds[item.Key] = missing.Where(m => m.Path.Length > 0).ToList();
            }
            else if (item.Action == PlanAction.Follow)
            {
                if (pass.Companions.TryGetValue(item.Key, out var id))
                    pass.Remap.Add(item.Key, id);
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
        var reason = InScope(item.Key, () =>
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

        pass.Remap.Add(item.Key, created!.TargetId);
        foreach (var companion in created.Companions ?? new Dictionary<string, string>())
            pass.Companions[companion.Key] = companion.Value;
    }

    /// <returns>False when a new object failed, so that the pass must be undone.</returns>
    private bool ConfigureAll(Pass pass)
    {
        var complete = true;
        foreach (var item in plan.Order.Where(i => i.HasValues))
        {
            if (MustStop) return false;
            if (_failures.ContainsKey(item.Key)) continue;

            var unmet = pass.Unmet[item.Key] = new List<UnmetReference>();
            var step = Step(item, pass, (path, target) => unmet.Add(Unmet(path, target)));
            pass.Written[item.Key] = step.Node;

            if (InScope(item.Key, () => executor.Configure(step, TargetId(pass, item)!)) is not { } reason) continue;

            // An object that was there before is back as it was, so only a new one spoils the pass.
            _failures[item.Key] = reason;
            complete &= !item.IsNew;
        }

        return complete;
    }

    private void ReadBackAll(Pass pass)
    {
        foreach (var item in plan.Order.Where(i => i.HasValues && !_failures.ContainsKey(i.Key)))
        {
            var reason = Attempt(() => pass.Differences[item.Key] = ReadBackComparison.Compare(
                pass.Written[item.Key], executor.ReadBack(TargetId(pass, item)!), item.Node!.Name));
            if (reason is not null)
                pass.Unread[item.Key] = $"it could not be read back: {reason}";
        }
    }

    private ComposeStep Step(PlanItem item, Pass pass, Action<string, string> unmet)
    {
        var node = NodeRefs.Portable(item.Node!, pass.Remap, key => Usable(pass, key), unmet);
        if (item.NewName is { } name)
        {
            node.Name = name;
            if (node.Members.ContainsKey("Name"))
                node.Members["Name"] = ValueNode.FromString(name);
        }

        return new ComposeStep(item.Key, item.Node!, node);
    }

    /// <returns>Null, or why the work failed and was undone.</returns>
    private string? InScope(string key, Action work)
    {
        var scope = executor.BeginObject(key);
        if (Attempt(work) is not { } reason)
            return Attempt(scope.Commit);

        scope.RollBack();
        return reason;
    }

    /// <returns>Null, or what went wrong.</returns>
    private static string? Attempt(Action work)
    {
        try
        {
            work();
            return null;
        }
        catch (Exception exception)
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
        pass.Unread.TryGetValue(item.Key, out var unread);

        var outcome = failed ? ComposeOutcome.NotCreated
            : item.Action == PlanAction.Use ? ComposeOutcome.Reused
            : item.Action == PlanAction.Update ? ComposeOutcome.Updated
            : unmet.Count + differences.Count > 0 || unread is not null ? ComposeOutcome.CreatedWithDifferences
            : ComposeOutcome.Created;

        var written = outcome is not (ComposeOutcome.NotCreated or ComposeOutcome.Reused);
        return new ComposeEntry(item.Key, item.Node?.Class, item.Node?.Name, item.Chosen, outcome,
            failed ? item.TargetId : TargetId(pass, item),
            written ? item.Support!.Limitations : Array.Empty<string>(),
            differences, unmet, item.Candidates,
            failed ? failure : unread ?? (item.IsNew ? null : item.Reason));
    }

    private static IReadOnlyList<T> Found<T>(Dictionary<string, List<T>> lists, string key) =>
        lists.TryGetValue(key, out var list) ? list : Array.Empty<T>();
}
