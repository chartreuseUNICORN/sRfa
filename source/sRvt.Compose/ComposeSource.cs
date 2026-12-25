using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Compose;

/// <summary>Reads what Compose needs of a capture file.</summary>
public static class ComposeSource
{
    /// <summary>
    /// A project capture of any version and layout, zipped or not, without what Compose never reads: the table of shapes,
    /// and the geometry of objects it cannot create. In a full capture those are most of the file, and Revit has to hold
    /// what is read here in its own memory.
    /// </summary>
    /// <remarks>Every object is there, because a reference is matched by what it leads to.</remarks>
    /// <exception cref="InvalidDataException">It is a family file.</exception>
    /// <exception cref="Exception">As <see cref="CaptureFileSource.Open"/>.</exception>
    public static DocumentCapture Read(string path)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));

        // The name is enough for a clearer message than that of the reader, which refuses the content too.
        var name = Path.GetFileName(path);
        if (new[] { ".family.json", ".family.json.gz" }.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("This is a family file. Only a project capture can be composed from.");

        using var file = CaptureFileSource.Open(path);
        var capture = file.Envelope;
        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var key in file.Keys().ToList())
        {
            if (file.Node(key) is not { } node) continue;

            if (ComposeSupport.Of(node).Level == SupportLevel.Unsupported)
                node.Geometry = null;
            nodes.Add(key, node);
        }

        capture.Nodes = nodes;
        return capture;
    }
}
