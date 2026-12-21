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
    /// <exception cref="JsonException">It is not JSON, or not declarations.</exception>
    public static CaptureDeclarations Parse(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        using var document = JsonDocument.Parse(json, ReadOptions);
        return new CaptureDeclarations(Declarations.Read(document.RootElement, null));
    }

    /// <summary>Decode the node <paramref name="key"/>, given as its text in the file, and bind it.</summary>
    /// <exception cref="JsonException">It is not JSON, or a value in it does not fit its place.</exception>
    public Node ReadNode(string key, string json)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        if (json is null) throw new ArgumentNullException(nameof(json));

        using var document = JsonDocument.Parse(json, ReadOptions);
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, CaptureCodec.WriterOptions))
            new DeclaredValueDecoder(_declarations, null).Node(writer, document.RootElement, $"nodes['{key}']");

        output.Position = 0; // the Stream overload: the byte[] one needs System.Memory on .NET Framework

        return JsonSerializer.Deserialize<Node>(output, CanonicalJson.Options.DeserializeOptions)
               ?? throw new JsonException("Deserialization returned null.");
    }
}
