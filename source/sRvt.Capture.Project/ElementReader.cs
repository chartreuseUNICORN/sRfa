using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using sRvt.Reflection.Walker;

namespace sRvt.Capture.Project;

/// <summary>
/// Reads one element the way <see cref="ProjectCapture"/> does, without its geometry, for a caller
/// that has to compare an element with a recorded one.
/// </summary>
public sealed class ElementReader
{
    private readonly CaptureContext _context;
    private readonly ObjectWalker _walker;

    public ElementReader(Document document, ScopeManifest manifest)
    {
        _context = new CaptureContext(document);
        _walker = new ObjectWalker(ProjectCapture.BuildOptions(manifest, _context));
    }

    public Node Read(Element element) => Read(element, out _);

    /// <param name="element">The element to read.</param>
    /// <param name="parameters">The parameter each of <see cref="Node.Parameters"/> was read from, in the same order.</param>
    public Node Read(Element element, out IReadOnlyList<Parameter> parameters)
    {
        var node = ProjectCapture.ElementNode(_walker, _context, element, element.UniqueId,
            new HashSet<string>(StringComparer.Ordinal), new List<string>(), out var read);
        parameters = read;
        return node;
    }

    /// <summary>A value that is not an element, such as a curve.</summary>
    public ValueNode ReadValue(object value) => _walker.Walk(value);
}
