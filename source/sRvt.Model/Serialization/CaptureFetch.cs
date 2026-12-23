// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace sRvt.Serialization;

/// <summary>Which references <see cref="CaptureFetch"/> follows from a node it takes.</summary>
public enum FetchDirection
{
    /// <summary>Out: what the node refers to and the shapes it uses.</summary>
    Uses,

    /// <summary>In: the nodes that refer to it.</summary>
    UsedBy,

    /// <summary>Both, from every node taken.</summary>
    Both
}

/// <summary>What <see cref="CaptureFetch.Fetch"/> takes.</summary>
public sealed class FetchOptions
{
    /// <summary>Null: no limit. 0: the starts only, what they refer to as stubs.</summary>
    public int? Depth { get; set; }

    public FetchDirection Direction { get; set; } = FetchDirection.Uses;

    /// <summary>The most full nodes, the starts included; what is cut is said in a warning. Null: no limit.</summary>
    public int? Limit { get; set; }

    /// <summary>Classes whose nodes are taken as stubs and never expanded. A start is taken whatever its class.</summary>
    public ISet<string> StopAt { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The sha256 of the source file, 64 lowercase hexadecimal digits, named in the result's warning and its record. Null: not named.</summary>
    public string? SourceSha256 { get; set; }
}

/// <summary>Random access to the nodes and shapes of one capture.</summary>
public interface ICaptureSource
{
    /// <summary>The capture without its nodes and shapes, which it may still hold; only its other members are read.</summary>
    DocumentCapture Envelope { get; }

    /// <summary>The node of <paramref name="key"/>, or null when there is none.</summary>
    Node? Node(string key);

    /// <summary>The geometry entry of <paramref name="hash"/>, or null when there is none.</summary>
    GeometryBlob? Shape(string hash);

    /// <summary>The keys of every node, in no particular order.</summary>
    IEnumerable<string> Keys();
}

/// <summary>Sources for <see cref="CaptureFetch"/> that are already in memory or in a spool.</summary>
public static class CaptureSources
{
    /// <summary>A whole capture. Nothing is copied.</summary>
    public static ICaptureSource Of(DocumentCapture capture) =>
        new Whole(capture ?? throw new ArgumentNullException(nameof(capture)));

    /// <summary>A capture whose nodes are in a spool, on disk or not.</summary>
    public static ICaptureSource Of(SpooledCapture capture) =>
        new Spooled(capture ?? throw new ArgumentNullException(nameof(capture)));

    private sealed class Whole(DocumentCapture capture) : ICaptureSource
    {
        public DocumentCapture Envelope => capture;

        public Node? Node(string key) => capture.Nodes is { } nodes && nodes.TryGetValue(key, out var node) ? node : null;

        public GeometryBlob? Shape(string hash) => capture.Geometry is { } shapes && shapes.TryGetValue(hash, out var shape) ? shape : null;

        public IEnumerable<string> Keys() => capture.Nodes?.Keys ?? Enumerable.Empty<string>();
    }

    private sealed class Spooled(SpooledCapture capture) : ICaptureSource
    {
        public DocumentCapture Envelope => capture.Envelope;

        public Node? Node(string key) => capture.Nodes.Node(key);

        public GeometryBlob? Shape(string hash) =>
            capture.Envelope.Geometry is { } shapes && shapes.TryGetValue(hash, out var shape) ? shape : null;

        public IEnumerable<string> Keys() => capture.Nodes.Keys;
    }
}

/// <summary>
/// A node together with its dependency chain, as a small, valid, self-contained capture (docs/SCHEMA-V2-RELATIONAL.md,
/// "Fetch"). The result says that it is a slice: <c>scope.selection.uniqueIds</c> lists its full nodes, and a warning
/// says what was fetched, from what.
/// </summary>
public static class CaptureFetch
{
    /// <summary>The start of the warning that says what a result was fetched from.</summary>
    public const string WarningPrefix = "fetched:";

    /// <param name="source">The capture.</param>
    /// <param name="starts">Node keys; each must be a node of the source.</param>
    /// <param name="options">Depth, direction, limit and classes to stop at.</param>
    /// <param name="refsTo">Reverse references, for UsedBy and Both. Null: one pass over Keys() builds them.</param>
    /// <exception cref="ArgumentException">
    /// No start, a start that is not a node of the source, or a sha256 that is not 64 lowercase hexadecimal digits.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">A negative depth or a limit below 1.</exception>
    public static SpooledCapture Fetch(ICaptureSource source, IReadOnlyCollection<string> starts, FetchOptions options,
        Func<string, IEnumerable<string>>? refsTo = null)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (starts is null) throw new ArgumentNullException(nameof(starts));
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (options.Depth < 0) throw new ArgumentOutOfRangeException(nameof(options), "The depth is 0 or more.");
        if (options.Limit < 1) throw new ArgumentOutOfRangeException(nameof(options), "The limit is 1 or more.");
        // What validation takes back: the record of a fetch is checked as any other part of a capture.
        if (options.SourceSha256 is { } sha && !FetchRecord.IsSha256(sha))
            throw new ArgumentException("The sha256 of the source is 64 lowercase hexadecimal digits.", nameof(options));

        var first = new SortedSet<string>(starts, StringComparer.Ordinal);
        if (first.Count == 0) throw new ArgumentException("There is no node to fetch.", nameof(starts));

        var keys = new HashSet<string>(source.Keys(), StringComparer.Ordinal);
        foreach (var key in first)
        {
            if (!keys.Contains(key)) throw new ArgumentException($"'{key}' is not a node of the capture.", nameof(starts));
        }

        var uses = options.Direction != FetchDirection.UsedBy;
        var usedBy = options.Direction == FetchDirection.Uses ? null : refsTo ?? ReverseReferences(source, keys);
        var classes = new Dictionary<string, string?>(StringComparer.Ordinal);

        var walk = new Walk(source);
        var taken = new Dictionary<string, Node>(StringComparer.Ordinal);
        var seen = new HashSet<string>(first, StringComparer.Ordinal);
        string? cut = null;
        int? cutAt = null;
        var level = first.ToList();
        for (var depth = 0; level.Count > 0; depth++)
        {
            var next = new SortedSet<string>(StringComparer.Ordinal);
            var expand = options.Depth is not { } most || depth < most;
            foreach (var key in level)
            {
                var node = source.Node(key) ?? throw new InvalidOperationException($"The node '{key}' went away.");
                taken.Add(key, node);
                if (!expand) continue;

                var candidates = uses ? walk.References(node) : new List<string>();
                if (usedBy is not null) candidates.AddRange(usedBy(key));
                foreach (var target in candidates)
                {
                    if (!keys.Contains(target) || seen.Contains(target) || next.Contains(target)) continue;
                    if (options.StopAt.Count > 0)
                    {
                        if (!classes.TryGetValue(target, out var type)) classes.Add(target, type = source.Node(target)?.Class);
                        if (type is not null && options.StopAt.Contains(type)) continue;
                    }

                    next.Add(target);
                }
            }

            level = new List<string>();
            foreach (var key in next)
            {
                if (options.Limit is { } limit && seen.Count >= limit)
                {
                    cutAt ??= depth + 1;
                    cut ??= $"{CutPrefix} the limit of {Text(limit)} full nodes cut the result at depth {Text(depth + 1)}, "
                            + $"where {Text(next.Count - level.Count)} more were to be taken; those that a full node refers to are stubs, and the rest are left out.";
                    break;
                }

                seen.Add(key);
                level.Add(key);
            }
        }

        // Every reference of a full node resolves: a target that was not taken is a stub.
        var nodes = new Dictionary<string, Node>(taken, StringComparer.Ordinal);
        var shapes = new SortedDictionary<string, GeometryBlob>(StringComparer.Ordinal);
        foreach (var pair in taken.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            foreach (var hash in walk.Shapes(pair.Value))
            {
                if (walk.Shape(hash) is { } shape) shapes[hash] = shape;
            }

            foreach (var target in walk.References(pair.Value))
            {
                if (nodes.ContainsKey(target) || !keys.Contains(target)) continue;
                var node = source.Node(target)!;
                nodes.Add(target, node.Stub == true
                    ? node
                    : new Node { Class = node.Class, Category = node.Category, Name = node.Name, Stub = true });
            }
        }

        var envelope = source.Envelope;
        var fromSlice = IsFetchedSlice(envelope);
        var result = new DocumentCapture
        {
            Kind = envelope.Kind,
            SchemaVersion = envelope.SchemaVersion,
            Source = envelope.Source,
            RevitVersion = envelope.RevitVersion,
            CapturedUtc = envelope.CapturedUtc,
            ScopeManifestHash = envelope.ScopeManifestHash,
            Geometry = new Dictionary<string, GeometryBlob>(shapes, StringComparer.Ordinal),
            Coverage = envelope.Coverage,
            Scope = new CaptureScope
            {
                AllElements = envelope.Scope?.AllElements ?? false,
                Geometry = envelope.Scope?.Geometry ?? (shapes.Values.Any(s => s.IsSummaryOnly()) ? GeometryLevels.Summary : GeometryLevels.Full),
                // The shapes are those of the source, tested or not as it says; without this a slice of an untested
                // capture would claim its shapes were tested (docs/FORMAT.md, "rebuildTested").
                RebuildTested = envelope.Scope?.RebuildTested,
                // What the source left out of its nodes, the slice lacks too. Its drill depth is not the slice's.
                Members = envelope.Scope?.Members,
                Parameters = envelope.Scope?.Parameters,
                RevitWarnings = envelope.Scope?.RevitWarnings,
                ViewElements = envelope.Scope?.ViewElements,
                ElementOverrides = envelope.Scope?.ElementOverrides,
                ScheduleCells = envelope.Scope?.ScheduleCells,
                // The full nodes, and only those: a node that is a stub in the source stays one, and is no more
                // selected here than any other stub.
                Selection = new ScopeSelection
                {
                    UniqueIds = taken.Where(p => p.Value.Stub != true).Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList()
                },
                Fetched = new FetchRecord
                {
                    Direction = Name(options.Direction),
                    Depth = options.Depth,
                    Limit = options.Limit,
                    CutAtDepth = cutAt,
                    SourceSha256 = options.SourceSha256,
                    FromSlice = fromSlice ? true : null
                }
            },
            // A slice of a slice says how it was fetched, and only that: what the source said of its own fetch would
            // read as said of this one.
            Warnings = new List<string>((envelope.Warnings ?? new List<string>()).Where(w => !fromSlice || !IsFetchWarning(w)))
            {
                Note(first, options, fromSlice)
            }
        };
        if (cut is not null) result.Warnings.Add(cut);
        if (envelope.Types is not null)
            result.Types = TypeUses.Of(new DocumentCapture { Nodes = nodes, Geometry = result.Geometry }).Needed(envelope.Types);

        return new SpooledCapture(result, NodeSpool.InMemory(nodes));
    }

    /// <summary>For each target, the keys of the nodes that refer to it: one pass over every node.</summary>
    /// <remarks>The references of a node's members, parameters and face materials, as the index records them; not those of its shapes.</remarks>
    private static Func<string, IEnumerable<string>> ReverseReferences(ICaptureSource source, HashSet<string> keys)
    {
        var reverse = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (source.Node(key) is not { } node) continue;
            foreach (var target in NodeReferences(node))
            {
                if (!reverse.TryGetValue(target, out var from)) reverse.Add(target, from = new SortedSet<string>(StringComparer.Ordinal));
                from.Add(key);
            }
        }

        return target => reverse.TryGetValue(target, out var from) ? from : Enumerable.Empty<string>();
    }

    /// <summary>The start of the warning that says the limit cut the walk.</summary>
    public const string CutPrefix = "fetch:";

    private static bool IsFetchWarning(string? warning) =>
        warning is not null && (warning.StartsWith(WarningPrefix, StringComparison.Ordinal) || warning.StartsWith(CutPrefix + " ", StringComparison.Ordinal));

    private static string Note(IEnumerable<string> starts, FetchOptions options, bool fromSlice)
    {
        var note = $"{WarningPrefix} {string.Join(", ", starts)}; direction {Name(options.Direction)}; "
                   + $"depth {(options.Depth is { } depth ? Text(depth) : "unlimited")}; "
                   + $"limit {(options.Limit is { } limit ? Text(limit) : "none")}";
        if (options.StopAt.Count > 0) note += $"; stop at {string.Join(", ", options.StopAt.OrderBy(c => c, StringComparer.Ordinal))}";
        if (options.SourceSha256 is { } sha) note += $"; from a {(fromSlice ? "fetched slice" : "capture")} of sha256 {sha}";
        else if (fromSlice) note += "; from a fetched slice";
        return note + ".";
    }

    /// <summary>
    /// Whether <paramref name="capture"/> is a fetched slice rather than a whole capture, as the capture states it:
    /// <see cref="Fetch"/> writes <c>scope.fetched</c>, and a capture of a model has none. A slice written before that
    /// field says so only in a warning that starts with <see cref="WarningPrefix"/>, which is read too. Its
    /// <c>scope.selection.uniqueIds</c> are then the full nodes; every other node is a stub, and counts of it are
    /// counts of the slice, not of the model.
    /// </summary>
    /// <remarks>
    /// A file says what it is, and a hand-edited one can say anything: this is not a check of where a file came from.
    /// A file without the field whose nodes are mostly stubs gets a warning from the validator
    /// (<see cref="DocumentCaptureValidator.Warnings(DocumentCapture)"/>).
    /// </remarks>
    public static bool IsFetchedSlice(DocumentCapture capture)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));
        return capture.Scope?.Fetched is not null
               || capture.Warnings?.Any(w => w is not null && w.StartsWith(WarningPrefix, StringComparison.Ordinal)) == true;
    }

    /// <summary>The name of a direction as the CLI takes it.</summary>
    public static string Name(FetchDirection direction) => direction switch
    {
        FetchDirection.UsedBy => "usedby",
        FetchDirection.Both => "both",
        _ => "uses"
    };

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>Node keys and built-in names in a node's members, parameter values and face materials, in that order.</summary>
    internal static IEnumerable<string> NodeReferences(Node node)
    {
        var refs = new List<string>();
        var shapes = new List<string>();
        foreach (var member in node.Members ?? new Dictionary<string, ValueNode>())
            Collect(member.Value, refs, shapes);
        foreach (var parameter in node.Parameters ?? new List<ParameterEntry>())
            Collect(parameter?.Value, refs, shapes);
        foreach (var placed in node.Geometry?.Shapes ?? new List<PlacedShape>())
        {
            foreach (var material in placed?.FaceMaterials ?? new List<string?>())
            {
                if (!string.IsNullOrEmpty(material)) refs.Add(material!);
            }
        }

        return refs;
    }

    private static void Collect(ValueNode? value, List<string> refs, List<string> shapes)
    {
        if (value is null) return;
        if (value.Kind == ValueKinds.Ref && !string.IsNullOrEmpty(value.Ref)) refs.Add(value.Ref!);
        if (value.Kind == ValueKinds.Geometry && !string.IsNullOrEmpty(value.Ref)) shapes.Add(value.Ref!);
        foreach (var member in value.Members ?? new Dictionary<string, ValueNode>())
            Collect(member.Value, refs, shapes);
        foreach (var item in value.Items ?? new List<ValueNode>())
            Collect(item, refs, shapes);
        foreach (var entry in value.Entries ?? new Dictionary<string, ValueNode>())
            Collect(entry.Value, refs, shapes);
    }

    /// <summary>What a node refers to and uses, its shapes read once each.</summary>
    private sealed class Walk(ICaptureSource source)
    {
        private readonly Dictionary<string, GeometryBlob?> _shapes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _shapeRefs = new(StringComparer.Ordinal);

        public GeometryBlob? Shape(string hash)
        {
            if (!_shapes.TryGetValue(hash, out var shape)) _shapes.Add(hash, shape = source.Shape(hash));
            return shape;
        }

        /// <summary>The keys of the shapes a node uses: its placed shapes and every value of kind <c>geometry</c>.</summary>
        public IEnumerable<string> Shapes(Node node)
        {
            var refs = new List<string>();
            var shapes = new List<string>();
            foreach (var member in node.Members ?? new Dictionary<string, ValueNode>())
                Collect(member.Value, refs, shapes);
            foreach (var parameter in node.Parameters ?? new List<ParameterEntry>())
                Collect(parameter?.Value, refs, shapes);
            foreach (var placed in node.Geometry?.Shapes ?? new List<PlacedShape>())
            {
                if (!string.IsNullOrEmpty(placed?.Shape)) shapes.Add(placed!.Shape!);
            }

            return shapes.Distinct(StringComparer.Ordinal);
        }

        /// <summary>What a node refers to, with what the members of its shapes' primitives refer to (such as a graphics style).</summary>
        public List<string> References(Node node)
        {
            var refs = NodeReferences(node).ToList();
            foreach (var hash in Shapes(node))
            {
                if (!_shapeRefs.TryGetValue(hash, out var of))
                {
                    of = new List<string>();
                    var ignored = new List<string>();
                    foreach (var primitive in TypeUses.Primitives(Shape(hash)))
                    {
                        foreach (var member in primitive.Members ?? new Dictionary<string, ValueNode>())
                            Collect(member.Value, of, ignored);
                    }

                    _shapeRefs.Add(hash, of);
                }

                refs.AddRange(of);
            }

            return refs;
        }
    }
}
