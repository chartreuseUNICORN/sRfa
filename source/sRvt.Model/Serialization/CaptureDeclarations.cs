using System;
using System.IO;
using System.Text.Json;

namespace sRvt.Serialization;

/// <summary>
/// The <c>declarations</c> of a version 2 project capture, for a reader that takes the file a node at a time rather
/// than through <see cref="DocumentCaptureFile"/>: a bare value or compact parameter means something only against them.
/// </summary>
/// <remarks>docs/FORMAT.md, "Declarations", has the rules.</remarks>
public sealed class CaptureDeclarations
{
    private static readonly JsonDocumentOptions ReadOptions = new() { MaxDepth = CanonicalJson.Options.DeserializeOptions.MaxDepth };

    private readonly Declarations _declarations;

    private CaptureDeclarations(Declarations declarations) => _declarations = declarations;

    /// <summary>No declarations: every value is tagged, as in a file that has none.</summary>
    public static CaptureDeclarations Empty { get; } = new(Declarations.Empty);

    /// <summary>Read the value of the top-level <c>declarations</c> member.</summary>
    /// <exception cref="JsonException">It is not JSON, not declarations, or breaks one of <see cref="CaptureLimits"/>.</exception>
    public static CaptureDeclarations Parse(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        if (System.Text.Encoding.UTF8.GetByteCount(json) > CaptureLimits.MaxDeclarationsBytes)
            throw new JsonTextRefusedException($"declarations is longer than {CaptureLimits.MaxDeclarationsBytes >> 20} MiB, the most a reader takes (docs/FORMAT.md, \"Limits\").");
        CaptureLimits.Check(json);
        using var document = JsonDocument.Parse(json, ReadOptions);
        return new CaptureDeclarations(Declarations.Read(document.RootElement, null));
    }

    /// <summary>Decode the node <paramref name="key"/> of <c>nodes</c>, given as its text in the file, and bind it.</summary>
    /// <exception cref="JsonException">It is not JSON, or a value in it does not fit its place.</exception>
    public Node ReadNode(string key, string json) => ReadNode(key, json, null);

    /// <summary>
    /// Decode the row <paramref name="key"/> of the table <paramref name="tableClass"/> of <c>tables</c>, given as its
    /// text in the file, and bind it: a node whose class is the table's name. Null <paramref name="tableClass"/> reads a
    /// node of <c>nodes</c>.
    /// </summary>
    /// <exception cref="JsonException">It is not JSON, a value in it does not fit its place, or a row has a <c>class</c> of its own.</exception>
    public Node ReadNode(string key, string json, string? tableClass)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        if (json is null) throw new ArgumentNullException(nameof(json));

        CaptureLimits.Check(json);
        using var document = JsonDocument.Parse(json, ReadOptions);
        using var output = new MemoryStream();
        var where = tableClass is null ? $"nodes['{key}']" : $"{CaptureCodec.TablesName}['{tableClass}']['{key}']";
        using (var writer = new Utf8JsonWriter(output, CaptureCodec.WriterOptions))
            new DeclaredValueDecoder(_declarations, null).Node(writer, document.RootElement, where, tableClass);

        output.Position = 0; // the Stream overload: the byte[] one needs System.Memory on .NET Framework

        return JsonSerializer.Deserialize<Node>(output, CanonicalJson.Options.DeserializeOptions)
               ?? throw new JsonException("Deserialization returned null.");
    }

    /// <summary>The content hash of a row, or of a node of <c>nodes</c> for a null <paramref name="tableClass"/>.</summary>
    internal string HashNode(byte[] json, string? tableClass) => new NodeHasher(_declarations).Hash(json, 0, json.Length, tableClass);

    /// <summary>Decode the entry <paramref name="hash"/> of <c>geometry</c>, given as its text in the file, and bind it.</summary>
    /// <exception cref="JsonException">It is not JSON, or a value in it does not fit its place.</exception>
    public GeometryBlob ReadShape(string hash, string json)
    {
        if (hash is null) throw new ArgumentNullException(nameof(hash));
        if (json is null) throw new ArgumentNullException(nameof(json));

        CaptureLimits.Check(json);
        using var document = JsonDocument.Parse(json, ReadOptions);
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, CaptureCodec.WriterOptions))
            new DeclaredValueDecoder(_declarations, null).Shape(writer, document.RootElement, $"geometry['{hash}']");

        output.Position = 0;

        return JsonSerializer.Deserialize<GeometryBlob>(output, CanonicalJson.Options.DeserializeOptions)
               ?? throw new JsonException("Deserialization returned null.");
    }
}
