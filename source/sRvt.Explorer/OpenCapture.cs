using System.Text.Json;
using sRvt.Index;
using sRvt.Serialization;

namespace sRvt.Explorer;

/// <summary>One object in a list.</summary>
internal sealed record ObjectRow(string Key, string? Class, string? Category, string? Name, bool Stub, bool Geometry)
{
    public static ObjectRow Of(IndexedNode node) =>
        new(node.Key, node.Class, node.Category, node.Name, node.IsStub, node.HasGeometry);
}

/// <summary>How many objects a class or category has.</summary>
internal sealed record Group(string? Name, int Count, int Stubs);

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
    private readonly object _gate = new();
    private readonly CaptureIndex _index;
    private readonly CaptureFileSource _source;
    private readonly WorkFolder _work;
    private readonly Dictionary<string, ObjectRow> _byKey;

    /// <summary>Every object, without its values, by name. About 100 bytes each and its texts.</summary>
    private readonly List<ObjectRow> _rows;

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
    }

    public string Path { get; }

    public string IndexPath { get; }

    public long Size { get; }

    /// <summary>The capture without its objects and shapes.</summary>
    public DocumentCapture Envelope => _source.Envelope;

    public int Count => _rows.Count;

    public IReadOnlyList<Group> Classes { get; }

    public IReadOnlyList<Group> Categories { get; }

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

    public ObjectRow? Row(string key) => _byKey.GetValueOrDefault(key);

    /// <summary>The object as canonical JSON. Null when the capture has none with this key.</summary>
    public string? ObjectJson(string key)
    {
        Node? node;
        lock (_gate)
            node = _source.Node(key);
        return node is null ? null : CanonicalJson.Serialize(node);
    }

    /// <summary>A shape as canonical JSON. Null when the capture has none with this hash.</summary>
    public string? ShapeJson(string hash)
    {
        GeometryBlob? shape;
        lock (_gate)
            shape = _source.Shape(hash);
        return shape is null ? null : CanonicalJson.Serialize(shape);
    }

    /// <summary>The objects of the capture that an object refers to, once each.</summary>
    public IReadOnlyList<ObjectRow> Uses(string key)
    {
        lock (_gate)
        {
            return _index.RefsFrom(key, int.MaxValue).Items.Where(r => r.TargetNode is not null)
                .Select(r => ObjectRow.Of(r.TargetNode!)).DistinctBy(r => r.Key).ToList();
        }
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
