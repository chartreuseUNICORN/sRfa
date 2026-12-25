using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Identity;

namespace sRvt.Compose;

internal enum PlanAction
{
    /// <summary>Nothing can be done; see <see cref="PlanItem.Reason"/>.</summary>
    Fail,

    /// <summary>Point at the object the target has.</summary>
    Use,

    Update,
    Create,

    /// <summary>It comes into being with <see cref="PlanItem.Owner"/>.</summary>
    Follow
}

internal sealed class PlanItem(string key, Node? node, bool chosen)
{
    public string Key { get; } = key;
    public Node? Node { get; } = node;

    /// <summary><see cref="Node"/> without what has no meaning in another document. Only for a node with a <see cref="Support"/> row.</summary>
    public Node Values => _values ??= Support!.Comparable(Node!);

    private Node? _values;

    public bool Chosen { get; } = chosen;

    public PlanAction Action { get; set; } = PlanAction.Fail;
    public SupportRow? Support { get; set; }

    /// <summary>True when it failed because its kind is not supported.</summary>
    public bool Unsupported { get; set; }

    public string? Reason { get; set; }
    public IReadOnlyList<string> Candidates { get; set; } = Array.Empty<string>();

    /// <summary>The object the target has, also when it cannot be updated; null when a copy was asked for.</summary>
    public string? TargetId { get; set; }

    public string? NewName { get; set; }
    public string? Owner { get; set; }

    /// <summary>Whether the result needs an entry for it.</summary>
    public bool Reported { get; set; } = chosen;

    /// <summary>The references that must have a target before it can be created.</summary>
    public List<NodeRef> Needs { get; } = new();

    /// <summary>The source keys of everything it pulls into the run.</summary>
    public HashSet<string> Uses { get; } = new(StringComparer.Ordinal);

    public bool IsNew => Action is PlanAction.Create or PlanAction.Follow;

    /// <summary>False for a stub, which has nothing to write or to check.</summary>
    public bool HasValues => Node is { Stub: not true };
}

/// <summary>What to do with each chosen object and everything it refers to, and in which order.</summary>
internal sealed class ComposePlan
{
    /// <summary>Every member of a cycle repeats its text, so a long one must be shortened.</summary>
    private const int LongestNamedCycle = 20;

    private readonly ComposeRequest _request;
    private readonly IComposeExecutor _executor;
    private readonly IReadOnlyList<SupportRow> _rows;
    private readonly Dictionary<string, Node> _nodes;
    private readonly HashSet<string> _chosen;
    private readonly KeyResolver _resolver;
    private readonly Dictionary<string, string> _owners;
    private readonly HashSet<string> _neededOwners;
    private readonly Dictionary<string, PlanItem> _items = new(StringComparer.Ordinal);
    private readonly Queue<PlanItem> _unread = new();
    private readonly Dictionary<string, HashSet<string>> _names = new(StringComparer.Ordinal);

    public ComposePlan(ComposeRequest request, IComposeExecutor executor, IReadOnlyList<SupportRow> rows)
    {
        _request = request;
        _executor = executor;
        _rows = rows;
        _nodes = request.Source.Nodes ?? new Dictionary<string, Node>();
        _chosen = new HashSet<string>(request.Keys, StringComparer.Ordinal);
        var target = executor.Target;
        _resolver = new KeyResolver(new CaptureKeyIndex(request.Source), target, request.Mapping, request.Earlier);
        _owners = CompanionObjects.Owners(_nodes);
        _neededOwners = new HashSet<string>(_owners.Where(o => IsWanted(o.Key)).Select(o => o.Value), StringComparer.Ordinal);

        foreach (var key in request.Keys)
            Decide(key);
        while (_unread.Count > 0)
            ReadRefs(_unread.Dequeue());
        Order = Sort();
        ConfigureOrder = SortForConfiguring(out var again);
        ConfigureAgain = again;

        EarlierEntries = (request.Earlier?.Entries ?? new Dictionary<string, string>())
            .Where(e => (BuiltInRefs.IsBuiltIn(e.Value) || target.Contains(e.Value)) && _resolver.IsStable(e.Key, e.Value))
            .ToList();
    }

    /// <summary>Every object reached, by source key.</summary>
    public IReadOnlyDictionary<string, PlanItem> Items => _items;

    /// <summary>What to create, follow or update, each after what it needs; ties by ordinal key.</summary>
    public IReadOnlyList<PlanItem> Order { get; }

    /// <summary>The same objects, each after everything it refers to, except in a cycle.</summary>
    public IReadOnlyList<PlanItem> ConfigureOrder { get; }

    /// <summary>Those that a cycle put before something they refer to.</summary>
    public IReadOnlyList<PlanItem> ConfigureAgain { get; }

    /// <summary>The entries of the caller's earlier table whose objects still exist and are still the same ones.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> EarlierEntries { get; }

    private PlanItem Decide(string key)
    {
        if (_items.TryGetValue(key, out var known)) return known;

        _nodes.TryGetValue(key, out var node);
        var item = _items[key] = new PlanItem(key, node, _chosen.Contains(key)) { Reported = IsWanted(key) };
        Settle(item);
        if (item.IsNew || item.Action == PlanAction.Update)
        {
            item.Reported = true;
            _unread.Enqueue(item);
        }

        return item;
    }

    private void Settle(PlanItem item)
    {
        var resolution = _resolver.Resolve(item.Key);
        item.TargetId = resolution.TargetId;
        item.Candidates = resolution.Outcome == ResolutionOutcome.Ambiguous ? resolution.Candidates : Array.Empty<string>();
        item.Reason = resolution.Reason;
        if (item.Node is not null)
            item.Support = ComposeSupport.Of(item.Node, _rows);

        if (_request.Mapping.ContainsKey(item.Key))
        {
            // The caller asked for that object, so creating another one is not an answer.
            if (resolution.Outcome == ResolutionOutcome.None) return;
        }
        else if (_owners.TryGetValue(item.Key, out var owner)
                 && (resolution.Outcome != ResolutionOutcome.Matched || IsWanted(owner)))
        {
            // If this creates the category, reading it makes the style follow: see TakeAlong.
            item.Uses.Add(owner);
            Decide(owner);
        }

        if (!_request.PolicyOverrides.TryGetValue(item.Key, out var policy))
            policy = item.Chosen ? _request.Policy : MatchPolicy.Reuse;

        var copies = policy == MatchPolicy.CreateCopy && resolution.MatchedBy == MatchedBy.LogicalKey;
        if (copies)
        {
            // Not even a failed copy stands for the original.
            item.TargetId = null;
            if (!CanCreate(item)) return;
            if (string.IsNullOrEmpty(item.Node!.Name))
            {
                item.Reason = "a copy needs a name, and it has none";
                return;
            }
        }

        var decision = copies
            ? MatchPolicies.Decide(resolution, policy, item.Node!.Name, Names(item.Node.Class!))
            : MatchPolicies.Decide(resolution, policy);

        switch (decision.Action)
        {
            case MatchAction.Reuse:
                item.Action = PlanAction.Use;
                break;
            case MatchAction.Update when CanWrite(item):
                item.Action = PlanAction.Update;
                break;
            case MatchAction.Create when CanCreate(item):
                if (MayCreate(item.Key))
                    item.Action = PlanAction.Create;
                else
                    item.Reason = "the target has no match for it, and the request does not ask for dependencies to be created";
                break;
            case MatchAction.CreateCopy:
                item.Action = PlanAction.Create;
                item.NewName = decision.NewName;
                Names(item.Node!.Class!).Add(decision.NewName!);
                break;
            case MatchAction.AskCaller:
                item.Unsupported = IsUnsupported(item);
                break;
        }
    }

    /// <summary>A stub has no members to tell its kind by, so it may be of any kind its class has a row for.</summary>
    private bool IsUnsupported(PlanItem item) =>
        item.Support is { Level: SupportLevel.Unsupported }
        && !(item.Node!.Stub == true && _rows.Any(r => r.ClassName == item.Node.Class && r.Level != SupportLevel.Unsupported));

    private bool IsWanted(string key) => _chosen.Contains(key) || _request.PolicyOverrides.ContainsKey(key);

    /// <summary>Whether the request asks for it: by name, as a dependency, or as the category of a graphics style it names.</summary>
    private bool MayCreate(string key) => _request.CreateDependencies || IsWanted(key) || _neededOwners.Contains(key);

    private bool CanWrite(PlanItem item)
    {
        if (item.Node is null)
        {
            item.Reason = "the capture has no such node";
        }
        else if (IsUnsupported(item))
        {
            item.Unsupported = true;
            item.Reason = item.Support!.Reason;
        }
        else if (item.Node.Stub == true)
        {
            item.Reason = "the capture holds only a stub of it, without its values";
        }
        else
        {
            return true;
        }

        return false;
    }

    private bool CanCreate(PlanItem item)
    {
        if (item.Node?.Class == CompanionObjects.Class)
        {
            item.Reason = "Revit makes it only together with its category, and this run does not create that";
            return false;
        }

        if (!CanWrite(item)) return false;
        if (!item.Support!.OnlySetInPlace) return true;

        item.Reason = "it can only be updated, never created";
        return false;
    }

    /// <summary>
    /// The names a copy must avoid: those in the target, and those in the capture, which this run
    /// may create as well.
    /// </summary>
    private HashSet<string> Names(string className)
    {
        if (!_names.TryGetValue(className, out var names))
        {
            _names[className] = names = new HashSet<string>(_executor.NamesInUse(className), StringComparer.OrdinalIgnoreCase);
            names.UnionWith(_nodes.Values.Where(n => n?.Class == className).Select(n => n.Name).OfType<string>());
        }

        return names;
    }

    private void ReadRefs(PlanItem item)
    {
        if (!item.HasValues) return;

        foreach (var reference in NodeRefs.Of(item.Values))
        {
            if (!reference.Raw)
            {
                var target = Decide(reference.Target);
                item.Uses.Add(target.Key);
                if (item.Action == PlanAction.Create && _owners.TryGetValue(target.Key, out var owner) && owner == item.Key)
                    TakeAlong(target, item);
            }

            if (item.Action == PlanAction.Create && item.Support!.IsConstruction(reference.Member))
                item.Needs.Add(reference);
        }
    }

    /// <summary>
    /// A graphics style goes where its category goes: if the run creates the category, the style is
    /// the new one, whatever was found for it by itself. Only the caller's mapping stands.
    /// </summary>
    private void TakeAlong(PlanItem style, PlanItem category)
    {
        if (style.Action == PlanAction.Follow || _request.Mapping.ContainsKey(style.Key)) return;

        style.Action = PlanAction.Follow;
        style.Owner = category.Key;
        style.TargetId = null;
        style.Candidates = Array.Empty<string>();
        style.Unsupported = false;
        style.Reported = true;
        style.Needs.Add(new NodeRef("", category.Key, ""));
        style.Uses.Add(category.Key);
        _unread.Enqueue(style);
    }

    private List<PlanItem> Sort()
    {
        var work = _items.Values.Where(i => i.IsNew || i.Action == PlanAction.Update).ToList();
        var waiting = new Dictionary<string, int>(StringComparer.Ordinal);
        var dependents = new Dictionary<string, List<PlanItem>>(StringComparer.Ordinal);
        foreach (var item in work)
        {
            var needs = NewNeeds(item);
            waiting[item.Key] = needs.Count;
            foreach (var need in needs)
            {
                if (!dependents.TryGetValue(need, out var list))
                    dependents[need] = list = new List<PlanItem>();
                list.Add(item);
            }
        }

        var order = new List<PlanItem>(work.Count);
        var ready = new SortedSet<string>(work.Where(i => waiting[i.Key] == 0).Select(i => i.Key), StringComparer.Ordinal);
        while (ready.Count > 0)
        {
            var key = ready.Min!;
            ready.Remove(key);
            order.Add(_items[key]);
            if (!dependents.TryGetValue(key, out var list)) continue;

            foreach (var dependent in list)
            {
                if (--waiting[dependent.Key] == 0)
                    ready.Add(dependent.Key);
            }
        }

        FailCycles(work.Where(i => waiting[i.Key] > 0).OrderBy(i => i.Key, StringComparer.Ordinal).ToList());
        return order;
    }

    /// <summary>
    /// Depth first, an object after what it uses. Only a use that leads back to an object still being
    /// visited is out of order, and that is a cycle. A graphics style does not count as using its
    /// category, which made it and uses it in turn.
    /// </summary>
    private List<PlanItem> SortForConfiguring(out List<PlanItem> again)
    {
        var work = new HashSet<string>(Order.Select(i => i.Key), StringComparer.Ordinal);
        List<string> Used(PlanItem item) =>
            item.Uses.Where(k => k != item.Owner && work.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();

        var order = new List<PlanItem>(Order.Count);
        var place = new Dictionary<string, int>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var open = new Stack<(PlanItem Item, List<string> Uses, int Next)>();
        foreach (var root in Order.Where(i => seen.Add(i.Key)))
        {
            open.Push((root, Used(root), 0));
            while (open.Count > 0)
            {
                var (item, uses, next) = open.Pop();
                if (next == uses.Count)
                {
                    place[item.Key] = order.Count;
                    order.Add(item);
                    continue;
                }

                open.Push((item, uses, next + 1));
                if (seen.Add(uses[next]))
                    open.Push((_items[uses[next]], Used(_items[uses[next]]), 0));
            }
        }

        again = order.Where(i => Used(i).Any(k => place[k] > place[i.Key])).ToList();
        return order;
    }

    private List<string> NewNeeds(PlanItem item) =>
        item.Needs.Where(n => !n.Raw).Select(n => n.Target).Where(t => _items[t].IsNew).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// Everything left over is in a cycle or needs something that is, so following one need from
    /// each must end in a cycle.
    /// </summary>
    private void FailCycles(List<PlanItem> stuck)
    {
        var left = stuck.ToDictionary(i => i.Key, StringComparer.Ordinal);
        var need = stuck.ToDictionary(i => i.Key,
            i => NewNeeds(i).Where(left.ContainsKey).OrderBy(k => k, StringComparer.Ordinal).First(), StringComparer.Ordinal);

        foreach (var start in stuck)
        {
            var path = new List<string>();
            var position = new Dictionary<string, int>(StringComparer.Ordinal);
            var key = start.Key;
            while (left[key].Action != PlanAction.Fail && !position.ContainsKey(key))
            {
                position[key] = path.Count;
                path.Add(key);
                key = need[key];
            }

            var cycleStart = position.TryGetValue(key, out var found) ? found : path.Count;
            var cycle = path.Skip(cycleStart).ToList();
            var named = cycle.Take(LongestNamedCycle).Select(k => $"'{k}'").ToList();
            if (cycle.Count > named.Count) named.Add($"{cycle.Count - named.Count} more");
            var reason = "a cycle, where each needs the next to be created first: "
                + string.Join(" -> ", named.Concat(named.Take(1)));
            for (var i = 0; i < path.Count; i++)
            {
                left[path[i]].Action = PlanAction.Fail;
                left[path[i]].Reason = i < cycleStart
                    ? $"it needs '{need[path[i]]}', which was not created"
                    : reason;
            }
        }
    }
}
