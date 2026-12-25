using System.Buffers.Binary;

namespace sRvt.Index;

/// <summary>The layout of an index file. docs/INDEX.md describes it.</summary>
internal static class IndexSchema
{
    /// <summary>
    /// Goes up with any change to the tables or to what is put in them. An index of another version is not
    /// read; it is built again.
    /// </summary>
    public const int Version = 4;

    /// <summary>SQLite's <c>application_id</c>: "sRvt" in ASCII.</summary>
    public const int ApplicationId = 0x73527674;

    // The column for numbers has no type, so that SQLite keeps 5.0 a double and 5 an integer.
    public const string Tables = """
        CREATE TABLE meta (name TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE word (id INTEGER PRIMARY KEY, text TEXT NOT NULL UNIQUE);
        CREATE TABLE node (id INTEGER PRIMARY KEY, key TEXT NOT NULL UNIQUE, class TEXT, category TEXT, name TEXT, folded TEXT,
            stub INTEGER NOT NULL, geometry INTEGER NOT NULL);
        CREATE TABLE value (node INTEGER NOT NULL, ord INTEGER NOT NULL, parameter INTEGER, path INTEGER NOT NULL,
            kind TEXT NOT NULL, state INTEGER NOT NULL, type INTEGER, number, text TEXT, unit TEXT, count INTEGER, reason TEXT,
            PRIMARY KEY (node, ord)) WITHOUT ROWID;
        CREATE TABLE parameter (node INTEGER NOT NULL, ord INTEGER NOT NULL, kind TEXT NOT NULL, key TEXT NOT NULL,
            storage TEXT, spec TEXT, display TEXT, PRIMARY KEY (node, ord)) WITHOUT ROWID;
        CREATE TABLE ref (node INTEGER NOT NULL, ord INTEGER NOT NULL, path INTEGER NOT NULL, target TEXT NOT NULL,
            PRIMARY KEY (node, ord)) WITHOUT ROWID;
        CREATE TABLE shape (node INTEGER NOT NULL, ord INTEGER NOT NULL, shape TEXT NOT NULL, placement TEXT,
            PRIMARY KEY (node, ord)) WITHOUT ROWID;
        CREATE TABLE box (node INTEGER PRIMARY KEY, x0 REAL NOT NULL, y0 REAL NOT NULL, z0 REAL NOT NULL,
            x1 REAL NOT NULL, y1 REAL NOT NULL, z1 REAL NOT NULL);
        """;

    /// <summary>Made after the rows are in, which is faster.</summary>
    public const string Indexes = """
        CREATE INDEX node_class ON node (class);
        CREATE INDEX node_category ON node (category);
        CREATE INDEX node_name ON node (name);
        CREATE INDEX value_path ON value (path);
        CREATE INDEX parameter_key ON parameter (key);
        CREATE INDEX ref_target ON ref (target);
        """;

    /// <summary>A name as it is searched without regard to case.</summary>
    public static string Fold(string name) => name.ToUpperInvariant();

    /// <summary>Whether the file is SQLite, which a capture never is.</summary>
    public static bool IsDatabase(string path) => Header(path) is not null;

    /// <summary>Whether the file says that it is an sRvt index, whatever its version and condition.</summary>
    public static bool IsIndex(string path) =>
        Header(path) is { } header && BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(68)) == ApplicationId;

    /// <summary>The 100 bytes that start every SQLite file (sqlite.org/fileformat.html). Null when they are not there.</summary>
    private static byte[]? Header(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var header = new byte[100];
        return file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
               && header.AsSpan().StartsWith("SQLite format 3\0"u8)
            ? header
            : null;
    }
}
