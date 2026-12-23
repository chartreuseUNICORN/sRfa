namespace sRvt.Explorer;

/// <summary>That one object is related to another. Between two objects there is one edge of each kind.</summary>
internal sealed class ModelEdge(int from, int to, string kind, bool computed)
{
    public int From { get; } = from;

    public int To { get; } = to;

    /// <summary>One of <see cref="GraphRelations.Kinds"/>.</summary>
    public string Kind { get; } = kind;

    /// <summary>Worked out from where the objects are. False: the capture records it.</summary>
    public bool Computed { get; } = computed;

    /// <summary>The members and parameters that say so, without the places in lists. Empty when it was worked out.</summary>
    public string[] Paths { get; set; } = [];

    public int Other(int end) => end == From ? To : From;
}

/// <summary>How often a kind of relation occurs.</summary>
internal sealed record RelationCount(string Id, string Text, bool Shown, int Recorded, int Computed);

/// <summary>All objects of a capture and how they relate: what it records, and what follows from where they are.</summary>
/// <remarks>Does not change once it is made, so several requests can use it at once.</remarks>
internal sealed class ModelGraph
{
    private readonly IReadOnlySet<string>[] _classes;
    private readonly Dictionary<string, int> _byKey;
    private readonly List<ModelEdge>[] _around;

    private ModelGraph(IReadOnlyList<ObjectRow> objects, IReadOnlyList<ModelEdge> edges, GraphRelations relations, Dictionary<string, int> byKey, ContainmentCheck containment)
    {
        (Objects, Edges, _byKey, Containment) = (objects, edges, byKey, containment);
        // All of them now, as finding one is not safe for several requests at once.
        _classes = objects.Select(o => relations.Line(o.Class)).ToArray();
        _around = new List<ModelEdge>[objects.Count];
        for (var i = 0; i < _around.Length; i++)
            _around[i] = [];
        foreach (var edge in edges)
        {
            _around[edge.From].Add(edge);
            _around[edge.To].Add(edge);
        }

        var counts = edges.GroupBy(e => (e.Kind, e.Computed)).ToDictionary(g => g.Key, g => g.Count());
        Relations = GraphRelations.Kinds.Select(k => new RelationCount(k.Id, k.Text, k.Shown, counts.GetValueOrDefault((k.Id, false)), counts.GetValueOrDefault((k.Id, true)))).ToList();
    }

    /// <summary>By name. An edge names its ends by their place in this list.</summary>
    public IReadOnlyList<ObjectRow> Objects { get; }

    public IReadOnlyList<ModelEdge> Edges { get; }

    public IReadOnlyList<RelationCount> Relations { get; }

    /// <summary>How what was worked out compares with what the capture records.</summary>
    public ContainmentCheck Containment { get; }

    public static ModelGraph Of(OpenCapture capture)
    {
        var relations = new GraphRelations(capture.Envelope.Types);
        var objects = capture.Rows;
        var byKey = new Dictionary<string, int>(objects.Count, StringComparer.Ordinal);
        for (var i = 0; i < objects.Count; i++)
            byKey.Add(objects[i].Key, i);

        var edges = new Dictionary<(int, int, string), ModelEdge>();
        var patterns = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var link in capture.Links())
        {
            var (from, to) = (byKey[link.Source], byKey[link.Target]);
            if (from == to)
                continue;

            var (kind, reversed) = relations.Of(objects[from].Class, link.Path, objects[to].Class, link.Target);
            // Both ends of a connection name each other.
            if (reversed || (kind == GraphRelations.Connection && from > to))
                (from, to) = (to, from);
            if (!edges.TryGetValue((from, to, kind), out var edge))
                edges.Add((from, to, kind), edge = new ModelEdge(from, to, kind, computed: false));
            if (!patterns.TryGetValue(link.Path, out var pattern))
                patterns.Add(link.Path, pattern = GraphRelations.Pattern(link.Path));
            if (!edge.Paths.Contains(pattern))
                edge.Paths = [.. edge.Paths, pattern];
        }

        // A parameter often says what a member says better: that a panel names its wall, beside that the wall is its host.
        var known = edges.Values.Where(e => e.Kind != GraphRelations.Other).Select(e => (Math.Min(e.From, e.To), Math.Max(e.From, e.To))).ToHashSet();
        foreach (var edge in edges.Values.Where(e => e.Kind == GraphRelations.Other && known.Contains((Math.Min(e.From, e.To), Math.Max(e.From, e.To)))).ToList())
            edges.Remove((edge.From, edge.To, edge.Kind));

        var recorded = edges.Values.Where(e => e.Kind is GraphRelations.Space or GraphRelations.Level or GraphRelations.View or GraphRelations.Phase).ToLookup(e => (e.From, e.Kind), e => objects[e.To].Key);
        var containment = Explorer.Containment.Find(capture, (row, name) => relations.Is(row.Class, name),
            (key, kind) => recorded[(byKey[key], kind)].ToHashSet(StringComparer.Ordinal),
            (key, kind, whole) => edges.TryAdd((byKey[key], byKey[whole], kind), new ModelEdge(byKey[key], byKey[whole], kind, computed: true)));
        return new ModelGraph(objects, [.. edges.Values], relations, byKey, containment);
    }

    /// <summary>The place of an object in <see cref="Objects"/>. Null when the capture has none with this key.</summary>
    public int? Find(string key) => _byKey.TryGetValue(key, out var at) ? at : null;

    /// <summary>The edges at an object, in both directions.</summary>
    public IReadOnlyList<ModelEdge> Around(int at) => _around[at];

    /// <summary>The class of an object and all it derives from.</summary>
    public IReadOnlySet<string> Classes(int at) => _classes[at];
}

