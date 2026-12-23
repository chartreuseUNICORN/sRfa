using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using sRvt.Serialization;

namespace sRvt.Index;

/// <summary>
/// A SQLite file made from a project capture, to browse and query it without loading it. The capture stays the
/// master: an index can be deleted and built again at any time. docs/INDEX.md has the details.
/// </summary>
/// <remarks>
/// <para>Every list has a limit and a fixed order. Nodes come in the order of their keys, and what is in a node in
/// the order of canonical JSON.</para>
/// <para>An index holds the same private data as its capture. Not thread-safe.</para>
/// </remarks>
public sealed class CaptureIndex : IDisposable
{
    /// <summary>The most <see cref="NodeQuery.Values"/> in one query.</summary>
    public const int MaxValueTests = 100;

    private const string Suffix = ".index.sqlite";

    private const string NodeColumns = "n.key, n.class, n.category, n.name, n.stub, n.geometry";
    private const string ValueColumns = "p.text, v.kind, v.state, t.text, v.number, v.text, v.unit, v.count, v.reason";
    private const string ValueWords = "JOIN word p ON p.id = v.path LEFT JOIN word t ON t.id = v.type";

    // "~1a2b3c4d.srvt-index.tmp". .gitignore has it too.
    private const string TemporarySuffix = ".srvt-index.tmp";

    // SQLITE_TOOBIG (sqlite.org/rescode.html).
    private const int TooBig = 18;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private readonly string _path;
    private readonly SqliteConnection _connection;

    private CaptureIndex(string path, SqliteConnection connection)
    {
        _path = path;
        _connection = connection;

        var version = Query("PRAGMA user_version", r => r.GetInt64(0)).Single();
        if (version != IndexSchema.Version)
        {
            throw new CaptureIndexException(IndexProblem.OtherVersion,
                $"The index has version {version}, and this library reads version {IndexSchema.Version}: {path}");
        }

        var meta = Query("SELECT name, value FROM meta", r => (Name: r.GetString(0), Value: r.GetString(1)))
            .ToDictionary(m => m.Name, m => m.Value);
        if (!meta.TryGetValue(Meta.CaptureHash, out var hash) || !meta.TryGetValue(Meta.FormatVersion, out var format)
            || !meta.TryGetValue(Meta.Envelope, out var envelope))
        {
            throw Damaged(null);
        }

        if (format != SchemaVersions.DocumentCaptureCurrent.ToString(CultureInfo.InvariantCulture))
        {
            throw new CaptureIndexException(IndexProblem.OtherVersion,
                $"The index is of a capture with schema v{format}, and this library reads v{SchemaVersions.DocumentCaptureCurrent}: {path}");
        }

        CaptureHash = hash;
        try
        {
            Envelope = DocumentCaptureFile.Parse(envelope);
        }
        catch (JsonException ex)
        {
            throw Damaged(ex);
        }
    }

    /// <summary>Lowercase hex sha256 of the capture's JSON, decompressed.</summary>
    public string CaptureHash { get; }

    /// <summary>
    /// Everything in the capture but the nodes, the geometry and the types. Its scope, coverage and warnings
    /// say what the capture cannot answer.
    /// </summary>
    public DocumentCapture Envelope { get; }

    /// <summary>Where the index of a capture is unless another place is given: beside it.</summary>
    public static string DefaultPath(string capturePath) => capturePath + Suffix;

    /// <summary>The capture whose <see cref="DefaultPath"/> this is. Null when it is not there.</summary>
    public static string? CaptureBeside(string indexPath) =>
        indexPath.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) && File.Exists(indexPath[..^Suffix.Length])
            ? indexPath[..^Suffix.Length]
            : null;

    /// <summary>Whether the file is an index or another SQLite database, and so not a capture.</summary>
    public static bool IsDatabase(string path) => IndexSchema.IsDatabase(path);

    /// <summary>
    /// Make the index of a capture, plain or gzip, and replace the one that is there. It appears only when it
    /// is complete; a build that fails changes nothing.
    /// </summary>
    /// <exception cref="JsonException">The file is not a well-formed capture.</exception>
    /// <exception cref="NotSupportedException">It is a document of another kind or version, or too unusual in its sizes.</exception>
    /// <exception cref="CaptureIndexException">There is a file at <paramref name="indexPath"/> that is not an index.</exception>
    /// <exception cref="IOException">A file cannot be read or written, or another program keeps the old index open.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read or written.</exception>
    public static void Build(string capturePath, string? indexPath = null)
    {
        var target = Path.GetFullPath(indexPath ?? DefaultPath(capturePath));
        if (File.Exists(target) && !IndexSchema.IsIndex(target))
            throw NotAnIndex(target, " It was not overwritten.");

        var folder = Path.GetDirectoryName(target)!;
        DeleteLeftovers(folder);
        var temporary = Path.Combine(folder, "~" + Guid.NewGuid().ToString("N")[..8] + TemporarySuffix);
        try
        {
            // Created here, because SQLite's own message for a folder that is missing or read-only says neither.
            new FileStream(temporary, FileMode.CreateNew).Dispose();
            string hash;
            try
            {
                using var connection = Connect(temporary, SqliteOpenMode.ReadWrite);
                using var writer = new IndexWriter(connection);
                (var envelope, hash) = CaptureReader.Read(capturePath, writer.Add);
                writer.Finish(envelope, hash);
            }
            catch (SqliteException ex)
            {
                throw new IOException($"The index could not be written: {ex.Message}", ex);
            }

            // SQLite did not wait for the disk.
            using (var file = new FileStream(temporary, FileMode.Open, FileAccess.ReadWrite))
                file.Flush(flushToDisk: true);

            Replace(temporary, target, hash);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>
    /// Delete the index beside a capture, if there is one. Call it before another capture is written to that
    /// path: the index would keep what the old one held, such as everything that the new one has redacted.
    /// </summary>
    /// <exception cref="CaptureIndexException">There is a file in its place that is not an index.</exception>
    /// <exception cref="IOException">Another program has the index open.</exception>
    public static void Delete(string capturePath)
    {
        var path = Path.GetFullPath(DefaultPath(capturePath));
        if (!File.Exists(path))
            return;
        if (!IndexSchema.IsIndex(path))
            throw NotAnIndex(path, " It was not deleted.");

        File.Delete(path);
    }

    /// <summary>Open an index by itself. Whether its capture has changed is not checked: <see cref="OpenFor"/> does that.</summary>
    /// <exception cref="CaptureIndexException">It is not an index that this library can read.</exception>
    public static CaptureIndex Open(string indexPath)
    {
        var path = Path.GetFullPath(indexPath);
        if (!File.Exists(path))
            throw new FileNotFoundException($"No such file: {indexPath}", indexPath);
        if (!IndexSchema.IsIndex(path))
            throw NotAnIndex(path, "");

        SqliteConnection? connection = null;
        try
        {
            connection = Connect(path, SqliteOpenMode.ReadOnly);
            return new CaptureIndex(path, connection);
        }
        catch (Exception ex)
        {
            connection?.Dispose();
            if (ex is SqliteException)
                throw Damaged(path, ex);
            throw;
        }
    }

    /// <summary>Open the index of a capture, and refuse it unless it was made from what the capture holds now.</summary>
    /// <remarks>Reads the whole capture file to hash it, which takes a small part of the time that loading it does.</remarks>
    /// <exception cref="CaptureIndexException">The index must not be used; see <see cref="CaptureIndexException.Problem"/>.</exception>
    public static CaptureIndex OpenFor(string capturePath, string? indexPath = null)
    {
        var path = indexPath ?? DefaultPath(capturePath);
        var index = Open(path);
        try
        {
            if (index.CaptureHash != CaptureReader.Hash(capturePath))
            {
                throw new CaptureIndexException(IndexProblem.OtherCapture,
                    $"The index was made from another capture, or from this one before it changed: {path}");
            }

            return index;
        }
        catch
        {
            index.Dispose();
            throw;
        }
    }

    /// <summary><see cref="OpenFor"/>, building the index first when there is none or the one there must not be used.</summary>
    /// <param name="capturePath">The capture.</param>
    /// <param name="built">Why the index was built, as a sentence. Null when the one there was used.</param>
    /// <param name="indexPath">Null for <see cref="DefaultPath"/>.</param>
    /// <exception cref="CaptureIndexException">There is a file in its place that is not an index.</exception>
    public static CaptureIndex OpenOrBuild(string capturePath, out string? built, string? indexPath = null)
    {
        try
        {
            if (File.Exists(indexPath ?? DefaultPath(capturePath)))
            {
                built = null;
                return OpenFor(capturePath, indexPath);
            }

            built = "There was no index.";
        }
        catch (CaptureIndexException ex) when (ex.Problem != IndexProblem.NotAnIndex)
        {
            built = ex.Message;
        }

        Build(capturePath, indexPath);
        return OpenFor(capturePath, indexPath);
    }

    /// <summary>The nodes that match, in the order of their keys.</summary>
    public IndexPage<IndexedNode> Find(NodeQuery query, int limit)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Values.Count > MaxValueTests)
            throw new ArgumentException($"A query can have at most {MaxValueTests} conditions on values, and this one has {query.Values.Count}.");

        var conditions = new List<string>();
        var arguments = new List<object>();
        string Argument(object value)
        {
            arguments.Add(value);
            return "$" + (arguments.Count - 1).ToString(CultureInfo.InvariantCulture);
        }

        if (query.Class is { } name)
            conditions.Add($"n.class = {Argument(name.Contains('.') ? name : "Autodesk.Revit.DB." + name)}");
        if (query.Category is not null)
            conditions.Add($"n.category = {Argument(query.Category)}");
        if (query.Name is not null)
            conditions.Add($"n.name = {Argument(query.Name)}");
        if (query.NameContains is { } part)
            conditions.Add($"instr(n.folded, {Argument(IndexSchema.Fold(part))}) > 0");
        foreach (var test in query.Values)
        {
            var from = test.IsParameter
                ? $"parameter q JOIN value v ON v.node = q.node AND v.ord = q.ord WHERE q.key = {Argument(test.Name)}"
                : $"value v WHERE v.parameter IS NULL AND v.path = (SELECT id FROM word WHERE text = {Argument(test.Name)})";
            conditions.Add($"n.id IN (SELECT v.node FROM {from}{string.Concat(Conditions(test, Argument).Select(c => " AND " + c))})");
        }

        var where = conditions.Count == 0 ? "" : "WHERE " + string.Join(" AND ", conditions);
        return Page($"SELECT {NodeColumns} FROM node n {where} ORDER BY n.key", r => ReadNode(r, 0), limit, [.. arguments]);
    }

    /// <summary>One node. Null when the capture has none with this key.</summary>
    public IndexedNode? Node(string key) =>
        Query($"SELECT {NodeColumns} FROM node n WHERE n.key = $0", r => ReadNode(r, 0), key).SingleOrDefault();

    /// <summary>The members of a node and everything in them, each container before what it holds.</summary>
    public IndexPage<IndexedValue> Members(string key, int limit) => Page(
        $"SELECT {ValueColumns} FROM node n JOIN value v ON v.node = n.id {ValueWords} WHERE n.key = $0 AND v.parameter IS NULL ORDER BY v.ord",
        r => ReadValue(r, 0), limit, key);

    /// <summary>The parameters of a node.</summary>
    public IndexPage<IndexedParameter> Parameters(string key, int limit) => Page(
        $"SELECT q.kind, q.key, q.storage, q.spec, q.display, {ValueColumns} FROM node n JOIN parameter q ON q.node = n.id "
        + $"JOIN value v ON v.node = q.node AND v.ord = q.ord {ValueWords} WHERE n.key = $0 ORDER BY q.ord",
        r => new IndexedParameter(r.GetString(0), r.GetString(1), Text(r, 2), Text(r, 3), Text(r, 4), ReadValue(r, 5)), limit, key);

    /// <summary>The shapes of a node. They are themselves only in the capture.</summary>
    public IndexPage<IndexedShape> Shapes(string key, int limit) => Page(
        "SELECT s.shape, s.placement FROM node n JOIN shape s ON s.node = n.id WHERE n.key = $0 ORDER BY s.ord",
        r => new IndexedShape(r.GetString(0), Text(r, 1)), limit, key);

    /// <summary>What a node refers to: in its members, then its parameters, then the materials of its faces.</summary>
    public IndexPage<IndexedRef> RefsFrom(string key, int limit) => Refs("n.key = $0", "r.ord", key, limit);

    /// <summary>What refers to a node, or to a built-in name, in the order of the nodes that do.</summary>
    /// <remarks>References inside a shape, such as the graphics style of an edge, are not in the index.</remarks>
    public IndexPage<IndexedRef> RefsTo(string target, int limit) => Refs("r.target = $0", "n.key, r.ord", target, limit);

    /// <summary>Every reference from one node of the capture to another, in the order of the file. Not those to a built-in name.</summary>
    /// <remarks>For a view of the capture as a whole. There can be hundreds of thousands; they share their texts.</remarks>
    public IReadOnlyList<IndexedLink> Links()
    {
        var keys = Query("SELECT id, key FROM node", r => (Id: r.GetInt64(0), Key: r.GetString(1))).ToDictionary(n => n.Id, n => n.Key);
        var paths = Query("SELECT id, text FROM word WHERE id IN (SELECT path FROM ref)", r => (Id: r.GetInt64(0), Text: r.GetString(1)))
            .ToDictionary(w => w.Id, w => w.Text);
        return Query("SELECT r.node, r.path, m.id FROM ref r JOIN node m ON m.key = r.target ORDER BY r.node, r.ord",
            r => new IndexedLink(keys[r.GetInt64(0)], paths[r.GetInt64(1)], keys[r.GetInt64(2)]));
    }

    /// <summary>The boxes of all nodes that have one.</summary>
    public IReadOnlyList<IndexedBox> Boxes() => Query(
        "SELECT n.key, b.x0, b.y0, b.z0, b.x1, b.y1, b.z1 FROM box b JOIN node n ON n.id = b.node ORDER BY b.node",
        r => new IndexedBox(r.GetString(0), (r.GetDouble(1), r.GetDouble(2), r.GetDouble(3)), (r.GetDouble(4), r.GetDouble(5), r.GetDouble(6))));

    /// <summary>The number that each node has at one member path, such as <c>Location.Point.X</c>. Nodes without one are left out.</summary>
    public IReadOnlyDictionary<string, double> Numbers(string path) => Query(
        "SELECT n.key, v.number FROM value v JOIN node n ON n.id = v.node WHERE v.parameter IS NULL "
        + "AND v.path = (SELECT id FROM word WHERE text = $0) AND typeof(v.number) IN ('integer', 'real')",
        r => (Key: r.GetString(0), Number: r.GetDouble(1)), path).ToDictionary(v => v.Key, v => v.Number, StringComparer.Ordinal);

    /// <summary>The type of the object that each node has at one member path, such as <c>Location.Curve</c>. Nodes without one are left out.</summary>
    public IReadOnlyDictionary<string, string> Types(string path) => Query(
        "SELECT n.key, t.text FROM value v JOIN node n ON n.id = v.node JOIN word t ON t.id = v.type WHERE v.parameter IS NULL AND v.kind = 'object' "
        + "AND v.path = (SELECT id FROM word WHERE text = $0)",
        r => (Key: r.GetString(0), Type: r.GetString(1)), path).ToDictionary(v => v.Key, v => v.Type, StringComparer.Ordinal);

    public void Dispose() => _connection.Dispose();

    private IndexPage<IndexedRef> Refs(string where, string order, string key, int limit) => Page(
        $"SELECT {NodeColumns}, p.text, r.target, {NodeColumns.Replace("n.", "m.")} FROM ref r JOIN node n ON n.id = r.node "
        + $"JOIN word p ON p.id = r.path LEFT JOIN node m ON m.key = r.target WHERE {where} ORDER BY {order}",
        r => new IndexedRef(ReadNode(r, 0), r.GetString(6), r.GetString(7), r.IsDBNull(8) ? null : ReadNode(r, 8)), limit, key);

    private static IEnumerable<string> Conditions(ValueTest test, Func<object, string> argument)
    {
        if (test.EqualTo is { } text)
        {
            object? number = null;
            if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
                number = integer;
            else if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) && double.IsFinite(real))
                number = real;

            yield return number is null ? $"v.text = {argument(text)}" : $"(v.text = {argument(text)} OR v.number = {argument(number)})";
        }

        if (test.Min is { } min)
            yield return $"v.number >= {argument(min)}";
        if (test.Max is { } max)
            yield return $"v.number <= {argument(max)}";
        if (test.State is { } state)
            yield return $"v.state = {argument((int)state)}";
    }

    private IndexPage<T> Page<T>(string sql, Func<SqliteDataReader, T> read, int limit, params object[] arguments)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // One more than asked for shows whether there are more.
        var items = Query($"{sql} LIMIT {((long)limit + 1).ToString(CultureInfo.InvariantCulture)}", read, arguments);
        var more = items.Count > limit;
        if (more)
            items.RemoveAt(limit);
        return new IndexPage<T>(items, more);
    }

    /// <param name="sql">Never holds anything that comes from a caller.</param>
    /// <param name="read">Reads one row.</param>
    /// <param name="arguments">The values of <c>$0</c>, <c>$1</c> and so on.</param>
    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params object[] arguments)
    {
        try
        {
            using var command = _connection.CreateCommand();
            command.CommandText = sql;
            for (var i = 0; i < arguments.Length; i++)
                command.Parameters.AddWithValue("$" + i.ToString(CultureInfo.InvariantCulture), arguments[i]);

            using var reader = command.ExecuteReader();
            var items = new List<T>();
            while (reader.Read())
                items.Add(read(reader));
            return items;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == TooBig)
        {
            throw new ArgumentException("A text in the query is too long.", ex);
        }
        catch (SqliteException ex)
        {
            throw Damaged(ex);
        }
    }

    private static IndexedNode ReadNode(SqliteDataReader r, int at) =>
        new(r.GetString(at), Text(r, at + 1), Text(r, at + 2), Text(r, at + 3), r.GetBoolean(at + 4), r.GetBoolean(at + 5));

    private static IndexedValue ReadValue(SqliteDataReader r, int at) =>
        new(r.GetString(at), r.GetString(at + 1), (ValueState)r.GetInt32(at + 2), Text(r, at + 3),
            r.IsDBNull(at + 4) ? null : r.GetValue(at + 4), Text(r, at + 5), Text(r, at + 6),
            r.IsDBNull(at + 7) ? null : r.GetInt64(at + 7), Text(r, at + 8));

    private static string? Text(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);

    private static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        // Without the pool, closing releases the file, so that it can be moved or replaced.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Put a finished index in its place. Windows refuses while another program has the old one open. That may be
    /// a process that has just built the same index, and then that one serves as well.
    /// </summary>
    private static void Replace(string temporary, string target, string hash)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                File.Move(temporary, target, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(target))
            {
                if (IsIndexOf(target, hash))
                    return;
                if (clock.Elapsed > Patience)
                {
                    throw new IOException($"The old index could not be replaced: {target}. Another program may have it open; "
                                          + $"close that and try again. ({ex.Message})", ex);
                }

                Thread.Sleep(50);
            }
        }
    }

    private static bool IsIndexOf(string path, string hash)
    {
        try
        {
            using var index = Open(path);
            return index.CaptureHash == hash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Delete what builds that were killed have left: it holds all that the capture does.</summary>
    private static void DeleteLeftovers(string folder)
    {
        if (!Directory.Exists(folder))
            return;

        foreach (var file in Directory.GetFiles(folder, "~*" + TemporarySuffix))
        {
            // Only names that Build makes. On Windows "?" in a pattern also matches no character at all.
            var id = Path.GetFileName(file)[1..^TemporarySuffix.Length];
            if (id.Length != 8 || !id.All(char.IsAsciiHexDigitLower))
                continue;

            try
            {
                // A build that still runs has its file open most of the time, and otherwise has just written it.
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromMinutes(10))
                    File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not a reason to fail this build.
            }
        }
    }

    private CaptureIndexException Damaged(Exception? inner) => Damaged(_path, inner);

    private static CaptureIndexException Damaged(string path, Exception? inner) =>
        new(IndexProblem.Damaged, $"The index is incomplete or corrupt: {path}", inner);

    private static CaptureIndexException NotAnIndex(string path, string more) =>
        new(IndexProblem.NotAnIndex, $"The file is not an sRvt index: {path}.{more}");
}
