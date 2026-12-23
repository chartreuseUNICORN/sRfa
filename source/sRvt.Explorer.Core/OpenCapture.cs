using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using sRvt.Explorer.Shapes;
using sRvt.Index;
using sRvt.Serialization;

namespace sRvt.Explorer;

/// <summary>One object in a list.</summary>
internal sealed record ObjectRow(string Key, string? Class, string? Category, string? Name, bool Stub, bool Geometry)
{
    /// <summary>
    /// The number Revit shows as the element's id. It is not in the capture: it is the end of the <c>UniqueId</c>, which
    /// holds the id the element was made with, so in a workshared model it can differ from the id it has now. Null for a
    /// key of another form, such as that of a category.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? ElementId { get; } = IdIn(Key);

    public static ObjectRow Of(IndexedNode node) =>
        new(node.Key, node.Class, node.Category, node.Name, node.IsStub, node.HasGeometry);

    /// <summary>A <c>UniqueId</c> is a GUID, a hyphen and 8 hexadecimal digits.</summary>
    private static long? IdIn(string key) =>
        key.Length == 45 && key[36] == '-' && Guid.TryParseExact(key.AsSpan(0, 36), "D", out _)
        && uint.TryParse(key.AsSpan(37), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) ? id : null;
}

/// <summary>How many objects a class or category has.</summary>
internal sealed record Group(string? Name, int Count, int Stubs);

/// <summary>A member that Revit has and the capture does not.</summary>
/// <param name="Area">A few words on why.</param>
/// <param name="Reason">The whole of it.</param>
internal sealed record AbsentMember(string Name, string? Area, string? Reason);

/// <summary>The members of one type of object: which class declares them, and which are not in the capture.</summary>
internal sealed record TypeMembers(IReadOnlyList<DeclaredGroup> Groups, IReadOnlyList<AbsentMember> Absent);

/// <summary>What a list of objects is narrowed to. What is not set does not narrow it.</summary>
internal sealed class ObjectFilter
{
    /// <summary>A class or category name; the empty text for the objects that have none.</summary>
    public string? Class { get; init; }

    public string? Category { get; init; }

    /// <summary>Words that must all be in the name, class, category or key, whatever the case of their letters.</summary>
    public string? Text { get; init; }

    public bool Stubs { get; init; } = true;

    public IReadOnlyList<ValueTest> Values { get; init; } = [];
}

/// <summary>
/// A capture that is open for browsing. The index answers searches, and objects and shapes are read from the file
/// one at a time, so the capture is never in memory as a whole. Safe for use by several requests at once.
/// </summary>
internal sealed class OpenCapture : IDisposable
{
    private const string Element = "Autodesk.Revit.DB.Element";

    private const string Workset = "Autodesk.Revit.DB.Workset";

    /// <summary>A member that captures made before December 2026 lack without saying so.</summary>
    private static readonly AbsentMember BoundingBox = new("BoundingBox", "recorded only with shapes",
        "Revit gives it for one view at a time. This capture has no box for this object, and no shapes to take one from.");

    private readonly object _gate = new();
    private readonly object _graphGate = new();
    private readonly CaptureIndex _index;
    private readonly CaptureFileSource _source;
    private readonly WorkFolder _work;
    private readonly Dictionary<string, ObjectRow> _byKey;

    /// <summary>Every object, without its values, by name. About 100 bytes each and its texts.</summary>
    private readonly List<ObjectRow> _rows;

    /// <summary>The names of the shared parameters whose definitions are in the capture. Read when first asked for.</summary>
    private readonly Lazy<Dictionary<Guid, string>> _sharedNames;

    /// <summary>The worksets by the number that the elements in them have. Read when first asked for.</summary>
    private readonly Lazy<Dictionary<long, ObjectRow>> _worksets;

    /// <summary>Which class declares which member. Worked out when first asked for.</summary>
    private readonly Lazy<ClassMembers> _classMembers;

    private ModelGraph? _graph;

    /// <summary>The members that the capture says it does not hold, by the class that declares them.</summary>
    private readonly ILookup<string, AbsentMember> _absent;

    private OpenCapture(string path, string indexPath, CaptureIndex index, CaptureFileSource source, WorkFolder work)
    {
        (Path, IndexPath, _index, _source, _work) = (path, indexPath, index, source, work);
        Size = new FileInfo(path).Length;
        _rows = index.Find(new NodeQuery(), int.MaxValue).Items.Select(ObjectRow.Of)
            .OrderBy(r => r.Name is null or "")
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Key, StringComparer.Ordinal)
            .ToList();
        _byKey = _rows.ToDictionary(r => r.Key, StringComparer.Ordinal);
        Classes = Groups(r => r.Class);
        Categories = Groups(r => r.Category);
        Hierarchy = ClassHierarchy.Of(Classes, Envelope.Types);
        // This mode does not keep an exception, so a read that failed is tried again.
        _sharedNames = new Lazy<Dictionary<Guid, string>>(ReadSharedNames, LazyThreadSafetyMode.PublicationOnly);
        _worksets = new Lazy<Dictionary<long, ObjectRow>>(ReadWorksets, LazyThreadSafetyMode.PublicationOnly);
        _absent = (Envelope.Coverage?.NotCaptured ?? [])
            .SelectMany(a => (a.Members ?? []).Select(m => (Dot: m.LastIndexOf('.'), Member: m, Area: a)))
            .Where(m => m.Dot > 0)
            .ToLookup(m => m.Member[..m.Dot], m => new AbsentMember(m.Member[(m.Dot + 1)..], m.Area.Area, m.Area.Reason), StringComparer.Ordinal);
        _classMembers = new Lazy<ClassMembers>(ReadClassMembers, LazyThreadSafetyMode.PublicationOnly);
    }

    public string Path { get; }

    public string IndexPath { get; }

    public long Size { get; }

    /// <summary>The capture without its objects and shapes.</summary>
    public DocumentCapture Envelope => _source.Envelope;

    public int Count => _rows.Count;

    public IReadOnlyList<Group> Classes { get; }

    public IReadOnlyList<Group> Categories { get; }

    /// <summary>The classes that have objects and all that they derive from, as far as the capture records it.</summary>
    public IReadOnlyList<ClassEntry> Hierarchy { get; }

    /// <summary>
    /// Open a capture of any version, zipped or not. The index is beside it, as <c>srvt</c> makes it, or in
    /// <paramref name="work"/> where that folder cannot be written. Takes over <paramref name="work"/>.
    /// </summary>
    public static OpenCapture Open(string path, WorkFolder work)
    {
        path = System.IO.Path.GetFullPath(path);
        CaptureFileSource? source = null;
        CaptureIndex? index = null;
        try
        {
            RequireProject(path);
            source = CaptureFileSource.Open(path, work.Path);
            var indexPath = CaptureIndex.DefaultPath(path);
            try
            {
                index = CaptureIndex.OpenOrBuild(path, out _, indexPath);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or CaptureIndexException)
            {
                // A read-only folder, an index that another program holds, or another file with its name.
                indexPath = System.IO.Path.Combine(work.Path, "index");
                index = CaptureIndex.OpenOrBuild(path, out _, indexPath);
            }

            return new OpenCapture(path, indexPath, index, source, work);
        }
        catch
        {
            index?.Dispose();
            source?.Dispose();
            work.Dispose();
            throw;
        }
    }

    /// <summary>The objects that match, by name, and how many there are in all.</summary>
    public (IReadOnlyList<ObjectRow> Rows, int Total) Find(ObjectFilter filter, int offset, int limit)
    {
        HashSet<string>? keys = null;
        if (filter.Values.Count > 0)
        {
            var query = new NodeQuery();
            query.Values.AddRange(filter.Values);
            lock (_gate)
                keys = _index.Find(query, int.MaxValue).Items.Select(n => n.Key).ToHashSet(StringComparer.Ordinal);
        }

        var words = (filter.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var found = _rows.Where(r =>
            (filter.Stubs || !r.Stub)
            && (filter.Class is null || (r.Class ?? "") == filter.Class)
            && (filter.Category is null || (r.Category ?? "") == filter.Category)
            && (keys is null || keys.Contains(r.Key))
            && words.All(w => Has(r.Name, w) || Has(r.Class, w) || Has(r.Category, w) || Has(r.Key, w))).ToList();
        return (found.Skip(offset).Take(limit).ToList(), found.Count);
    }

    /// <summary>The objects that match what someone typed, the likeliest first, by class.</summary>
    public SearchResult Search(string text, bool stubs, int limit) => ObjectSearch.Find(_rows, text, stubs, limit);

    public ObjectRow? Row(string key) => _byKey.GetValueOrDefault(key);

    /// <summary>The object with its values. Null when the capture has none with this key.</summary>
    public Node? Node(string key)
    {
        lock (_gate)
            return _source.Node(key);
    }

    /// <summary>The object as canonical JSON. Null when the capture has none with this key.</summary>
    public string? ObjectJson(string key) => Node(key) is { } node ? CanonicalJson.Serialize(node) : null;

    /// <summary>The object that is the type of another. Null when it has none, or the capture does not hold it.</summary>
    public ObjectRow? TypeOf(string key, Node node)
    {
        // An object that is there only for its geometry has the member and no parameters.
        var parameter = node.Parameters?.Find(p => p is { Kind: ParameterKinds.BuiltIn, Key: "ELEM_TYPE_PARAM" })?.Value;
        return Target(parameter) ?? Target(node.Members?.GetValueOrDefault("GetTypeId"));

        ObjectRow? Target(ValueNode? value) =>
            value is { Kind: ValueKinds.Ref, Ref: { } target } && target != key ? Row(target) : null;
    }

    /// <summary>The workset that an object is in. Null when the capture does not hold it, as for one that Revit made itself.</summary>
    public ObjectRow? WorksetOf(Node node) =>
        NumberIn(node, "WorksetId") is { } number ? _worksets.Value.GetValueOrDefault(number) : null;

    /// <summary>
    /// The names of the shared parameters among these, by <see cref="ParameterEntry.Key"/>. One whose definition the
    /// capture does not hold is left out.
    /// </summary>
    public IReadOnlyDictionary<string, string> SharedNames(IEnumerable<ParameterEntry> parameters)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            if (parameter is { Kind: ParameterKinds.Shared, Key: { } key } && Guid.TryParse(key, out var guid)
                && _sharedNames.Value.TryGetValue(guid, out var name))
                names[key] = name;
        }

        return names;
    }

    /// <summary>
    /// The members of an object, and of the objects in it, by the class that declares them, with those that the capture
    /// does not hold; for each type. A type whose bases the capture does not record is left out.
    /// </summary>
    public IReadOnlyDictionary<string, TypeMembers> Declared(Node node)
    {
        var members = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        // An object that was not read itself, or only for its geometry, says nothing of what its class has.
        if (node.Stub != true && node.Members is { Count: > 1 })
            ClassMembers.Collect(members, node.Class, node.Members);

        var types = new Dictionary<string, TypeMembers>(StringComparer.Ordinal);
        foreach (var (type, present) in members)
        {
            var absent = new Dictionary<string, AbsentMember>(StringComparer.Ordinal);
            var known = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var by in _classMembers.Value.Line(type))
            {
                foreach (var member in by == Element ? _absent[by].Append(BoundingBox) : _absent[by])
                {
                    if (!present.Contains(member.Name) && absent.TryAdd(member.Name, member))
                        known.Add(member.Name, by);
                }
            }

            var groups = _classMembers.Value.Groups(type, present.Concat(absent.Keys), known);
            if (groups.Count > 0)
                types.Add(type, new TypeMembers(groups, absent.Values.ToList()));
        }

        return types;
    }

    /// <summary>A shape. Null when the capture has none with this hash.</summary>
    public GeometryBlob? Shape(string hash)
    {
        lock (_gate)
            return _source.Shape(hash);
    }

    /// <summary>The hashes of all shapes that objects have, once each. Reads every object that has one.</summary>
    public IReadOnlyList<string> ShapeKeys() =>
        _rows.Where(r => r.Geometry).SelectMany(r => Node(r.Key)?.Geometry?.Shapes ?? []).Select(s => s.Shape).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

    /// <summary>A shape as canonical JSON. Null when the capture has none with this hash.</summary>
    public string? ShapeJson(string hash) => Shape(hash) is { } shape ? CanonicalJson.Serialize(shape) : null;

    /// <summary>Whether the capture has something to draw of an object. With sizes and positions only, it has not.</summary>
    public bool HasPreview(Node node) =>
        node.Geometry?.Shapes.Any(s => s.Shape is { } hash && Shape(hash) is { } shape && ShapeMesher.CanDraw(shape)) == true;

    /// <summary>What to draw of an object. Null when there is none, or nothing to draw.</summary>
    public Preview? ObjectPreview(string key) => Node(key)?.Geometry is { } geometry ? Preview.Of(geometry, Shape) : null;

    /// <summary>What to draw of a shape. Null when there is none, or nothing to draw.</summary>
    public Preview? ShapePreview(string hash) => Shape(hash) is { } shape ? Preview.Of(shape, hash) : null;

    /// <summary>The objects of the capture that an object refers to, once each.</summary>
    public IReadOnlyList<ObjectRow> Uses(string key)
    {
        lock (_gate)
        {
            return _index.RefsFrom(key, int.MaxValue).Items.Where(r => r.TargetNode is not null)
                .Select(r => ObjectRow.Of(r.TargetNode!)).DistinctBy(r => r.Key).ToList();
        }
    }

    /// <summary>All objects and how they relate. Worked out when first asked for, which takes a moment for a large capture.</summary>
    public ModelGraph Graph()
    {
        lock (_graphGate)
            return _graph ??= ModelGraph.Of(this);
    }

    /// <summary>Every object, stubs included, by name.</summary>
    public IReadOnlyList<ObjectRow> Rows => _rows;

    /// <summary>Every reference between two objects of the capture.</summary>
    public IReadOnlyList<IndexedLink> Links()
    {
        lock (_gate)
            return _index.Links();
    }

    /// <summary>The box of every object that has one, in feet.</summary>
    public IReadOnlyList<IndexedBox> Boxes()
    {
        lock (_gate)
            return _index.Boxes();
    }

    /// <summary>The number each object has at a member path.</summary>
    public IReadOnlyDictionary<string, double> Numbers(string path)
    {
        lock (_gate)
            return _index.Numbers(path);
    }

    /// <summary>The type of what each object has at a member path.</summary>
    public IReadOnlyDictionary<string, string> Types(string path)
    {
        lock (_gate)
            return _index.Types(path);
    }

    /// <summary>What refers to an object or a built-in name, and from where in it.</summary>
    public IndexPage<IndexedRef> UsedBy(string target, int limit)
    {
        lock (_gate)
            return _index.RefsTo(target, limit);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _index.Dispose();
            _source.Dispose();
            _work.Dispose();
        }
    }

    private Dictionary<Guid, string> ReadSharedNames()
    {
        var names = new Dictionary<Guid, string>();
        foreach (var row in _rows.Where(r => r is { Class: "Autodesk.Revit.DB.SharedParameterElement", Stub: false, Name: not (null or "") }))
        {
            if (Node(row.Key)?.Members?.GetValueOrDefault("GuidValue") is { Kind: ValueKinds.String, AsString: { } text }
                && Guid.TryParse(text, out var guid))
                names.TryAdd(guid, row.Name!);
        }

        return names;
    }

    private Dictionary<long, ObjectRow> ReadWorksets()
    {
        var worksets = new Dictionary<long, ObjectRow>();
        foreach (var row in _rows.Where(r => r is { Class: Workset, Stub: false }))
        {
            if (Node(row.Key) is { } node && NumberIn(node, "Id") is { } number)
                worksets.TryAdd(number, row);
        }

        return worksets;
    }

    /// <summary>The number of a <c>WorksetId</c> that an object has as a member.</summary>
    private static long? NumberIn(Node node, string member) =>
        node.Members?.GetValueOrDefault(member)?.Members?.GetValueOrDefault("IntegerValue")?.AsInteger;

    /// <summary>All objects of a class have the same members, so a few of each are enough; more find more types inside them.</summary>
    private ClassMembers ReadClassMembers()
    {
        const int Sample = 3;
        var members = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var rows in _rows.Where(r => !r.Stub && r.Class is not (null or "")).GroupBy(r => r.Class!, StringComparer.Ordinal))
        {
            foreach (var row in rows.Take(Sample))
            {
                IReadOnlyList<IndexedValue> values;
                lock (_gate)
                    values = _index.Members(row.Key, int.MaxValue).Items;
                // An object that is there only for its geometry has one member, and says nothing of its class.
                if (values.Count > 1)
                    ClassMembers.Collect(members, rows.Key, values);
            }
        }

        return new ClassMembers(Envelope.Types, members);
    }

    /// <summary>Tell a family capture by its name, for a clearer message than that of the readers.</summary>
    private static void RequireProject(string path)
    {
        const string Family = "This is a family capture. The explorer opens project captures only.";
        var name = System.IO.Path.GetFileName(path);
        if (name.EndsWith(".family.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".family.json.gz", StringComparison.OrdinalIgnoreCase))
            throw new JsonException(Family);
    }

    private List<Group> Groups(Func<ObjectRow, string?> by) => _rows.GroupBy(r => by(r) ?? "", StringComparer.Ordinal)
        .Select(g => new Group(g.Key, g.Count(), g.Count(r => r.Stub)))
        .OrderBy(g => g.Name == "").ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private static bool Has(string? text, string word) => text?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;
}
