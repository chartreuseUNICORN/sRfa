namespace sRvt.Explorer;

/// <summary>What a graph is narrowed to. What is not set does not narrow it.</summary>
internal sealed class GraphFilter
{
    /// <summary>Classes to show, with all that derive from them. Empty: all.</summary>
    public IReadOnlyList<string> Classes { get; init; } = [];

    /// <summary>Classes to leave out, with all that derive from them.</summary>
    public IReadOnlyList<string> Without { get; init; } = [];

    public IReadOnlyList<string> Categories { get; init; } = [];

    /// <summary>Words that must all be in the name, class, category or key.</summary>
    public string Text { get; init; } = "";

    /// <summary>Kinds of relations. Null: those that <see cref="RelationKind.Shown"/> says.</summary>
    public IReadOnlyList<string>? Relations { get; init; }

    /// <summary>Whether to follow relations that were worked out from where objects are.</summary>
    public bool Computed { get; init; } = true;

    public bool Stubs { get; init; }
}

/// <summary>One dot of a graph: an object, or all objects of a class.</summary>
/// <param name="Id">The key of the object, or the name of the class.</param>
/// <param name="Row">The object. Null for a class.</param>
/// <param name="Class">Full name; the empty text for none.</param>
/// <param name="Count">Objects of the class that match; 1 for an object.</param>
/// <param name="Degree">Relations that the filter leaves, shown or not.</param>
/// <param name="Hidden">How many of them lead to objects that the graph does not show.</param>
/// <param name="Start">Whether the graph was asked to start here.</param>
internal sealed record GraphNode(string Id, ObjectRow? Row, string Class, int Count, int Degree, int Hidden, bool Start);

/// <param name="Count">How many relations between objects it stands for.</param>
/// <param name="Computed">How many of them were worked out.</param>
/// <param name="Paths">The members that say so, the most frequent first.</param>
internal sealed record GraphEdge(string From, string To, string Relation, int Count, int Computed, IReadOnlyList<string> Paths);

/// <param name="Total">How many objects or classes there would be without the limit.</param>
internal sealed record GraphPart(IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges, int Total);

/// <summary>Takes from the graph of a model a part that can be drawn.</summary>
internal static class GraphQuery
{
    private const int MostPaths = 5;

    /// <summary>The classes and how many relations there are between their objects: the whole model at a glance.</summary>
    public static GraphPart OfClasses(ModelGraph graph, GraphFilter filter, int limit)
    {
        var fits = new Fits(graph, filter);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < graph.Objects.Count; i++)
        {
            if (fits.Object(i))
                counts[Class(i)] = counts.GetValueOrDefault(Class(i)) + 1;
        }

        var between = graph.Edges.Where(e => fits.Edge(e) && fits.Object(e.From) && fits.Object(e.To)).GroupBy(e => (From: Class(e.From), To: Class(e.To), e.Kind)).ToList();
        var degrees = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var group in between)
        {
            degrees[group.Key.From] = degrees.GetValueOrDefault(group.Key.From) + group.Count();
            if (group.Key.To != group.Key.From)
                degrees[group.Key.To] = degrees.GetValueOrDefault(group.Key.To) + group.Count();
        }

        // What is related to nothing says nothing in a graph of relations, so it goes first when there is no room.
        var shown = counts.OrderByDescending(c => degrees.ContainsKey(c.Key)).ThenByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal)
            .Take(limit).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        var hidden = new Dictionary<string, int>(StringComparer.Ordinal);
        var edges = new List<GraphEdge>();
        foreach (var group in between)
        {
            var (from, to, kind) = group.Key;
            if (shown.ContainsKey(from) && shown.ContainsKey(to))
                edges.Add(Edge(from, to, kind, [.. group]));
            else if (shown.ContainsKey(from))
                hidden[from] = hidden.GetValueOrDefault(from) + group.Count();
            else if (shown.ContainsKey(to))
                hidden[to] = hidden.GetValueOrDefault(to) + group.Count();
        }

        return new GraphPart(shown.Select(c => new GraphNode(c.Key, null, c.Key, c.Value, degrees.GetValueOrDefault(c.Key), hidden.GetValueOrDefault(c.Key), false)).ToList(),
            Ordered(edges), counts.Count);

        string Class(int i) => graph.Objects[i].Class ?? "";
    }

    /// <summary>The objects that match, those with the most relations first when there is no room for all, and the relations between them.</summary>
    /// <param name="graph">The graph.</param>
    /// <param name="filter">Which objects and relations to show.</param>
    /// <param name="limit">The most objects to show.</param>
    /// <param name="around">Also what they are related to, of any class or name, as far as there is room; that of the most of them first.</param>
    public static GraphPart OfObjects(ModelGraph graph, GraphFilter filter, int limit, bool around = false)
    {
        var fits = new Fits(graph, filter);
        var all = Enumerable.Range(0, graph.Objects.Count).Where(fits.Object).ToList();
        if (around)
            return WithAround(graph, filter, all, limit);
        var shown = all.Count <= limit ? all : all.Select(i => (i, Degree: fits.Around(i).Count())).OrderByDescending(n => n.Degree).ThenBy(n => n.i).Take(limit).Select(n => n.i).ToList();
        return Part(graph, fits, shown, new HashSet<int>(), all.Count);
    }

    private static GraphPart WithAround(ModelGraph graph, GraphFilter filter, List<int> all, int limit)
    {
        var fits = new Fits(graph, new GraphFilter { Without = filter.Without, Relations = filter.Relations, Computed = filter.Computed, Stubs = filter.Stubs });
        // A third of the room is for what is around them.
        var most = Math.Max(1, limit - limit / 3);
        var shown = all.Count <= most ? all.ToList() : all.Select(i => (i, Degree: fits.Around(i).Count())).OrderByDescending(n => n.Degree).ThenBy(n => n.i).Take(most).Select(n => n.i).ToList();
        var inside = shown.ToHashSet();
        shown.AddRange(shown.SelectMany(i => fits.Around(i).Select(e => e.Other(i)).Distinct()).Where(i => !inside.Contains(i))
            .GroupBy(i => i).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Take(limit - shown.Count).Select(g => g.Key).ToList());
        return Part(graph, fits, shown, new HashSet<int>(), all.Count);
    }

    /// <summary>Some objects and what is related to them, step by step.</summary>
    /// <param name="graph">The graph.</param>
    /// <param name="starts">Keys of the objects to start from. They are shown whatever the filter says.</param>
    /// <param name="steps">How many relations to follow.</param>
    /// <param name="hub">
    /// An object with more relations than this is shown and not followed, or everything would be two steps away through its
    /// level. The starts are always followed.
    /// </param>
    /// <param name="filter">Which objects and relations to follow.</param>
    /// <param name="limit">The most objects to show; the nearest come first.</param>
    /// <returns>Null when the capture has none of the starts.</returns>
    public static GraphPart? Near(ModelGraph graph, IEnumerable<string> starts, int steps, int hub, GraphFilter filter, int limit)
    {
        var from = starts.Select(graph.Find).OfType<int>().Distinct().Take(limit).ToList();
        if (from.Count == 0)
            return null;

        var fits = new Fits(graph, filter);
        var first = from.ToHashSet();
        var seen = from.ToHashSet();
        var shown = from.ToList();
        var ring = from;
        for (var step = 0; step < steps && ring.Count > 0; step++)
        {
            var next = new List<int>();
            // In turns, so that where there is no room for all, one object with many does not crowd out the rest.
            var turns = ring.Select(i => (At: i, Edges: fits.Around(i).ToList())).Where(n => first.Contains(n.At) || n.Edges.Count <= hub)
                .SelectMany(n => n.Edges.Select((e, turn) => (Turn: turn, To: e.Other(n.At)))).OrderBy(n => n.Turn);
            foreach (var (_, to) in turns)
            {
                if (seen.Add(to))
                    next.Add(to);
            }

            shown.AddRange(next.Take(Math.Max(0, limit - shown.Count)));
            ring = next;
        }

        return Part(graph, fits, shown, first, seen.Count);
    }

    private static GraphPart Part(ModelGraph graph, Fits fits, IReadOnlyList<int> shown, IReadOnlySet<int> starts, int total)
    {
        var inside = shown.ToHashSet();
        inside.UnionWith(starts);
        var nodes = new List<GraphNode>();
        var edges = new List<GraphEdge>();
        foreach (var i in shown)
        {
            int degree = 0, hidden = 0;
            foreach (var edge in graph.Around(i).Where(fits.Edge))
            {
                var other = edge.Other(i);
                if (!inside.Contains(other) && !fits.Object(other))
                    continue;
                degree++;
                if (!inside.Contains(other))
                    hidden++;
                else if (edge.From == i)
                    edges.Add(Edge(graph.Objects[edge.From].Key, graph.Objects[edge.To].Key, edge.Kind, [edge]));
            }

            var row = graph.Objects[i];
            nodes.Add(new GraphNode(row.Key, row, row.Class ?? "", 1, degree, hidden, starts.Contains(i)));
        }

        return new GraphPart(nodes, Ordered(edges), total);
    }

    private static GraphEdge Edge(string from, string to, string kind, IReadOnlyList<ModelEdge> all) => new(from, to, kind, all.Count, all.Count(e => e.Computed),
        all.SelectMany(e => e.Paths).GroupBy(p => p, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(MostPaths).Select(g => g.Key).ToList());

    private static List<GraphEdge> Ordered(List<GraphEdge> edges) => edges.OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal).ThenBy(e => e.Relation, StringComparer.Ordinal).ToList();

    /// <summary>Tests objects and edges against a filter. An object is tested once.</summary>
    private sealed class Fits
    {
        private readonly ModelGraph _graph;
        private readonly GraphFilter _filter;
        private readonly HashSet<string> _kinds;
        private readonly string[] _words;
        private readonly bool?[] _objects;
        private readonly Dictionary<string, bool> _classes = new(StringComparer.Ordinal);

        public Fits(ModelGraph graph, GraphFilter filter)
        {
            (_graph, _filter, _objects) = (graph, filter, new bool?[graph.Objects.Count]);
            _kinds = (filter.Relations ?? GraphRelations.Kinds.Where(k => k.Shown).Select(k => k.Id)).ToHashSet(StringComparer.Ordinal);
            _words = filter.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        }

        public bool Edge(ModelEdge edge) => _kinds.Contains(edge.Kind) && (_filter.Computed || !edge.Computed);

        public bool Object(int i) => _objects[i] ??= Test(i);

        /// <summary>The edges at an object that lead to one that fits.</summary>
        public IEnumerable<ModelEdge> Around(int i) => _graph.Around(i).Where(e => Edge(e) && Object(e.Other(i)));

        private bool Test(int i)
        {
            var row = _graph.Objects[i];
            if ((row.Stub && !_filter.Stubs) || (_filter.Categories.Count > 0 && !_filter.Categories.Contains(row.Category ?? "")))
                return false;
            if (!_classes.TryGetValue(row.Class ?? "", out var fits))
            {
                var line = _graph.Classes(i);
                fits = (_filter.Classes.Count == 0 || _filter.Classes.Any(c => c == (row.Class ?? "") || line.Contains(c)))
                       && !_filter.Without.Any(c => c == (row.Class ?? "") || line.Contains(c));
                _classes.Add(row.Class ?? "", fits);
            }

            return fits && Array.TrueForAll(_words, w => Has(row.Name, w) || Has(row.Class, w) || Has(row.Category, w) || Has(row.Key, w));
        }

        private static bool Has(string? text, string word) => text?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;
    }
}
