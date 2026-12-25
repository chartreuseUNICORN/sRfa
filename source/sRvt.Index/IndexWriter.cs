using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using sRvt.Serialization;

namespace sRvt.Index;

/// <summary>Fills an empty database with the nodes of one capture.</summary>
internal sealed class IndexWriter : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SqliteTransaction? _transaction;
    private readonly List<SqliteCommand> _commands = [];
    private readonly SqliteCommand _meta, _word, _node, _value, _parameter, _ref, _shape, _box;
    private readonly Dictionary<string, long> _words = new(StringComparer.Ordinal);
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);

    // Paths and units can make an index far larger than its capture, when a long name is above many values:
    // the capture has the name once, and the index has it in the path of each. Characters so far, and allowed.
    private long _repeated;
    private long _allowed;

    // The node at hand, the next place in it, and the place of the parameter at hand.
    private long _id;
    private int _ord;
    private int? _root;

    public IndexWriter(SqliteConnection connection)
    {
        _connection = connection;

        // A build that fails is thrown away, so it needs neither a journal nor to wait for the disk.
        Execute($"PRAGMA journal_mode = OFF; PRAGMA synchronous = OFF; PRAGMA application_id = {IndexSchema.ApplicationId}; "
                + $"PRAGMA user_version = {IndexSchema.Version};");
        _transaction = connection.BeginTransaction();
        Execute(IndexSchema.Tables);

        _meta = Insert("meta", 2);
        _word = Insert("word", 2);
        _node = Insert("node", 8);
        _value = Insert("value", 12);
        _parameter = Insert("parameter", 7);
        _ref = Insert("ref", 4);
        _shape = Insert("shape", 4);
        _box = Insert("box", 7);
    }

    /// <param name="key">The node's key.</param>
    /// <param name="node">The node.</param>
    /// <param name="bytesRead">How much of the capture was read to get here.</param>
    public void Add(string key, Node node, long bytesRead)
    {
        _allowed = (16L << 20) + 10 * bytesRead;
        if (!_keys.Add(key))
            throw new JsonException($"duplicate key '{key}' in nodes.");

        _id++;
        _ord = 0;
        Run(_node, _id, key, node.Class, node.Category, node.Name, node.Name is null ? null : IndexSchema.Fold(node.Name), node.Stub == true, node.Geometry is not null);

        // In the order canonical JSON has, whatever the order of this file.
        _root = null;
        foreach (var member in Sorted(node.Members))
            AddValue(ValuePath.Member(null, member.Key), member.Value, null);

        foreach (var parameter in node.Parameters ?? [])
        {
            if (parameter?.Kind is null || parameter.Key is null)
                throw new JsonException($"nodes['{key}'] has a parameter without a kind or a key.");

            _root = _ord;
            Run(_parameter, _id, _ord, parameter.Kind, parameter.Key, parameter.StorageType, parameter.Spec, parameter.Display);
            AddValue(ValuePath.Parameter(parameter.Kind, parameter.Key), parameter.Value, null);
        }

        if (BoxOf(node) is { } box && box.All(double.IsFinite))
            Run(_box, [_id, .. box.Cast<object>()]);

        var shapes = node.Geometry?.Shapes ?? [];
        for (var i = 0; i < shapes.Count; i++)
        {
            if (shapes[i]?.Shape is not { } shape)
                throw new JsonException($"nodes['{key}'].geometry.shapes[{i}] names no shape.");

            Run(_shape, _id, i, shape, shapes[i].PlacementHash);

            // Once for each material, not for each face.
            foreach (var material in (shapes[i].FaceMaterials ?? []).OfType<string>().Distinct(StringComparer.Ordinal))
                Run(_ref, _id, _ord++, Word(ValuePath.FaceMaterials(i)), material);
        }
    }

    public void Finish(DocumentCapture envelope, string hash)
    {
        Run(_meta, Meta.CaptureHash, hash);
        Run(_meta, Meta.FormatVersion, SchemaVersions.DocumentCaptureCurrent.ToString(CultureInfo.InvariantCulture));
        Run(_meta, Meta.Envelope, CanonicalJson.Serialize(envelope));
        Execute(IndexSchema.Indexes);
        Execute("ANALYZE;");
        _transaction!.Commit();
    }

    public void Dispose()
    {
        _commands.ForEach(c => c.Dispose());
        _transaction?.Dispose();
    }

    private void AddValue(string path, ValueNode? value, string? unit)
    {
        if (value?.Kind is null)
            throw new JsonException($"The value at {path} of a node has no kind.");

        var text = value.Kind switch
        {
            ValueKinds.Ref or ValueKinds.Geometry => value.Ref,
            ValueKinds.Bool => value.AsBool is { } b ? (b ? "true" : "false") : null,
            _ => value.AsString
        };
        // Cast, or the compiler makes a double of every integer.
        object? number = value.AsBool is { } flag ? flag : value.AsInteger is { } integer ? (object)integer : value.AsDouble;
        var count = value.Items?.Count ?? value.Entries?.Count ?? value.Count;

        var ord = _ord++;
        unit = value.Kind == ValueKinds.Double ? unit : null;
        Repeat(unit);
        Run(_value, _id, ord, _root, Word(path), value.Kind, (int)State(value, text, count), Word(value.TypeName), number, text,
            unit, count, value.Reason);
        if (value is { Kind: ValueKinds.Ref, Ref: not null })
            Run(_ref, _id, ord, Word(path), value.Ref);

        // Revit's objects that hold a number in a unit of their own say which. Other numbers are in Revit's
        // internal units. Of what quantity is in the spec of a parameter, and nowhere for a member.
        var memberUnit = value.Members is { } members && members.TryGetValue("GetUnitTypeId", out var id) ? id?.AsString : null;
        foreach (var member in Sorted(value.Members))
            AddValue(ValuePath.Member(path, member.Key), member.Value, memberUnit);
        for (var i = 0; i < (value.Items?.Count ?? 0); i++)
            AddValue(ValuePath.Item(path, i), value.Items![i], null);
        foreach (var entry in Sorted(value.Entries))
            AddValue(ValuePath.Entry(path, entry.Key), entry.Value, null);
    }

    private static ValueState State(ValueNode value, string? text, int? count) => value.Kind switch
    {
        ValueKinds.Denied when value.Reason == CaptureRedactor.Redacted => ValueState.Redacted,
        ValueKinds.Denied or ValueKinds.Truncated or ValueKinds.Error => ValueState.NotCaptured,
        ValueKinds.Null => ValueState.Empty,
        ValueKinds.String when string.IsNullOrEmpty(text) => ValueState.Empty,
        ValueKinds.List or ValueKinds.Map when count is null or 0 => ValueState.Empty,
        _ => ValueState.Value
    };

    /// <summary>
    /// The two corners of the box around a node. That of its shapes comes first: the member, which elements without shapes
    /// have too, is Revit's own box, and can hold things that are not seen. Null when there is neither.
    /// </summary>
    private static double[]? BoxOf(Node node)
    {
        if (node.Geometry?.Box is { Min: { } min, Max: { } max })
            return [min.X, min.Y, min.Z, max.X, max.Y, max.Z];
        if (node.Members?.GetValueOrDefault("BoundingBox")?.Members is not { } box || Point("Min", box) is not { } from || Point("Max", box) is not { } to)
            return null;

        // The corners are in the coordinates of the box's own transform. Turned, the box around them is larger.
        var transform = box.GetValueOrDefault("Transform")?.Members;
        if (transform is null || Point("Origin", transform) is not { } origin || Point("BasisX", transform) is not { } x
            || Point("BasisY", transform) is not { } y || Point("BasisZ", transform) is not { } z)
            return [.. from, .. to];
        var corners = Enumerable.Range(0, 8).Select(c => Enumerable.Range(0, 3).Select(axis => origin[axis]
            + x[axis] * ((c & 1) == 0 ? from : to)[0] + y[axis] * ((c & 2) == 0 ? from : to)[1] + z[axis] * ((c & 4) == 0 ? from : to)[2]).ToArray()).ToList();
        return [.. Enumerable.Range(0, 3).Select(axis => corners.Min(c => c[axis])), .. Enumerable.Range(0, 3).Select(axis => corners.Max(c => c[axis]))];

        static double[]? Point(string name, Dictionary<string, ValueNode> members) =>
            members.GetValueOrDefault(name)?.Members is { } p && p.GetValueOrDefault("X")?.AsDouble is { } px
            && p.GetValueOrDefault("Y")?.AsDouble is { } py && p.GetValueOrDefault("Z")?.AsDouble is { } pz ? [px, py, pz] : null;
    }

    private static IEnumerable<KeyValuePair<string, ValueNode>> Sorted(Dictionary<string, ValueNode>? values) =>
        values?.OrderBy(v => v.Key, StringComparer.Ordinal) ?? Enumerable.Empty<KeyValuePair<string, ValueNode>>();

    /// <summary>Paths and type names repeat in every node of a class, so the file has each once.</summary>
    private long? Word(string? text)
    {
        if (text is null)
            return null;

        if (!_words.TryGetValue(text, out var id))
        {
            Repeat(text);
            id = _words.Count + 1;
            _words.Add(text, id);
            Run(_word, id, text);
        }

        return id;
    }

    private void Repeat(string? text)
    {
        _repeated += text?.Length ?? 0;
        if (_repeated > _allowed)
        {
            throw new NotSupportedException("Names in this capture are so long, and above so many values, that its index would be "
                                            + "many times larger than the capture. No index was made.");
        }
    }

    private SqliteCommand Insert(string table, int columns)
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        var names = Enumerable.Range(0, columns).Select(i => "$" + i.ToString(CultureInfo.InvariantCulture)).ToList();
        command.CommandText = $"INSERT INTO {table} VALUES ({string.Join(", ", names)})";
        names.ForEach(n => command.Parameters.AddWithValue(n, DBNull.Value));
        _commands.Add(command);
        return command;
    }

    private static void Run(SqliteCommand command, params object?[] values)
    {
        for (var i = 0; i < values.Length; i++)
            command.Parameters[i].Value = values[i] ?? DBNull.Value;
        command.ExecuteNonQuery();
    }

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

/// <summary>The names in the <c>meta</c> table.</summary>
internal static class Meta
{
    public const string CaptureHash = "captureHash";
    public const string FormatVersion = "formatVersion";

    /// <summary>The capture without nodes, geometry and types, as JSON.</summary>
    public const string Envelope = "envelope";
}
