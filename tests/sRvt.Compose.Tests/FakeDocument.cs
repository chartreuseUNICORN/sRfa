using sRvt.Identity;
using sRvt.Serialization;

namespace sRvt.Compose.Tests;

/// <summary>
/// A target document in memory. Its scopes nest as Revit's do: committing an inner one only hands
/// its work to the enclosing one, which can still undo it.
/// </summary>
internal sealed class FakeDocument : IComposeExecutor
{
    private readonly Stack<Action> _undo = new();
    private int _depth;
    private int _nextId = 1;

    public Dictionary<string, Node> Nodes { get; } = new(StringComparer.Ordinal);

    public HashSet<string> FailCreate { get; } = [];
    public HashSet<string> FailConfigure { get; } = [];
    public HashSet<string> FailCommit { get; } = [];
    public bool FailRunCommit { get; set; }

    /// <summary>Makes a failed commit leave its work behind.</summary>
    public bool FailUndo { get; set; }

    /// <summary>What committing an object's scope warns about, by source key.</summary>
    public Dictionary<string, string[]> Warn { get; } = new(StringComparer.Ordinal);

    public bool FailBeginObject { get; set; }
    public bool RefuseDuplicateNames { get; set; }

    /// <summary>Source keys whose companions are not reported.</summary>
    public bool ForgetCompanions { get; set; }

    /// <summary>Changes what is stored after configuring, by source key.</summary>
    public Dictionary<string, Action<Node>> Tamper { get; } = new(StringComparer.Ordinal);

    /// <summary>Source keys of the objects that are said to be duplicates of another.</summary>
    public HashSet<string> Duplicated { get; } = [];

    /// <summary>What configuring an object does to others, by source key.</summary>
    public Dictionary<string, Action> SideEffect { get; } = new(StringComparer.Ordinal);

    public List<string> Created { get; } = [];
    public List<string> Configured { get; } = [];
    public int Runs { get; private set; }

    public ITargetIndex Target => new CaptureKeyIndex(new DocumentCapture { Source = "Target", Nodes = Nodes });

    public IEnumerable<string> NamesInUse(string className) =>
        Nodes.Values.Where(n => n.Class == className && n.Name is not null).Select(n => n.Name!).ToList();

    public IComposeScope BeginRun()
    {
        _depth.Should().Be(0, "runs do not nest");
        Runs++;
        return new Scope(this, () => FailRunCommit);
    }

    public IObjectScope BeginObject(string sourceKey)
    {
        _depth.Should().Be(1, "an object's scope is inside the run's and no other");
        if (FailBeginObject) throw new InvalidOperationException("planted in begin");
        return new Scope(this, () => FailCommit.Contains(sourceKey), Warn.TryGetValue(sourceKey, out var warnings) ? warnings : []);
    }

    public CreatedObject Create(ComposeStep step)
    {
        _depth.Should().Be(2);
        Created.Add(step.SourceKey);
        if (RefuseDuplicateNames && NamesInUse(step.Node.Class!).Contains(step.Node.Name)) throw new InvalidOperationException("name in use");
        var node = new Node { Class = step.Node.Class, Category = step.Node.Category, Name = step.Node.Name };
        if (step.Source.Class != Samples.Db + "Category")
        {
            var id = $"target-{_nextId++}";
            Put(id, node);
            if (FailCreate.Contains(step.SourceKey)) throw new InvalidOperationException("planted in create");
            return new CreatedObject(id, Duplicated: Duplicated.Contains(step.SourceKey));
        }

        var key = $"Category:{step.Node.Members["Parent"].Ref}/{step.Node.Name}";
        Put(key, node);
        var companions = new Dictionary<string, string>();
        foreach (var style in step.Source.Members["GetGraphicsStyle"].Entries!)
        {
            var id = $"target-{_nextId++}";
            Put(id, new Node
            {
                Class = Samples.Db + "GraphicsStyle",
                Name = step.Node.Name,
                Members =
                {
                    ["GraphicsStyleCategory"] = ValueNode.FromRef(key),
                    ["GraphicsStyleType"] = ValueNode.FromEnum(Samples.Db + "GraphicsStyleType", style.Key)
                }
            });
            companions[style.Value.Ref!] = id;
        }

        return new CreatedObject(key, ForgetCompanions ? null : companions);
    }

    public void Configure(ComposeStep step, string targetId)
    {
        _depth.Should().Be(2);
        Configured.Add(step.SourceKey);
        foreach (var reference in NodeRefs.Of(step.Node))
            (Nodes.ContainsKey(reference.Target) || BuiltInRefs.IsBuiltIn(reference.Target)).Should().BeTrue($"{reference} must be in the target");

        var node = CanonicalJson.Deserialize<Node>(CanonicalJson.Serialize(step.Node));
        node.Members = node.Members.Where(m => m.Value.Kind != ValueKinds.Denied).ToDictionary(m => m.Key, m => m.Value);
        node.Members["UniqueId"] = ValueNode.FromString(targetId);
        if (Tamper.TryGetValue(step.SourceKey, out var tamper)) tamper(node);
        Put(targetId, node);
        if (SideEffect.TryGetValue(step.SourceKey, out var effect)) effect();
        if (FailConfigure.Contains(step.SourceKey)) throw new InvalidOperationException("planted in configure");
    }

    public Node ReadBack(string targetId) => Nodes[targetId];

    private void Put(string id, Node node)
    {
        if (Nodes.TryGetValue(id, out var before))
            _undo.Push(() => Nodes[id] = before);
        else
            _undo.Push(() => Nodes.Remove(id));
        Nodes[id] = node;
    }

    private sealed class Scope : IObjectScope
    {
        private readonly FakeDocument _document;
        private readonly Func<bool> _failCommit;
        private readonly int _start;
        private readonly string[] _warnings;
        private bool _closed;

        public IReadOnlyList<string> Warnings { get; private set; } = [];

        public Scope(FakeDocument document, Func<bool> failCommit, string[]? warnings = null)
        {
            _warnings = warnings ?? [];
            _document = document;
            _failCommit = failCommit;
            _start = document._undo.Count;
            document._depth++;
        }

        public void Commit()
        {
            if (_failCommit())
            {
                if (_document.FailUndo)
                {
                    Close();
                    throw new ComposeUndoException("planted in undo");
                }

                RollBack();
                throw new InvalidOperationException("planted in commit");
            }

            Close();
            Warnings = _warnings;
        }

        public void RollBack()
        {
            Close();
            while (_document._undo.Count > _start)
                _document._undo.Pop()();
        }

        private void Close()
        {
            _closed.Should().BeFalse("a scope ends once");
            _closed = true;
            _document._depth--;
        }
    }
}
