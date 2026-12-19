using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using sRvt.Reflection;
using sRvt.Reflection.Walker;

namespace sRvt.Capture.Project;

/// <summary>
/// Reads one element or category the way <see cref="ProjectCapture"/> does, without its geometry, for a
/// caller that has to compare it with a recorded one, and finds it by the key it is recorded with.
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

    public Node Read(Category category) => ProjectCapture.CategoryNode(_walker, category, CaptureContext.CategoryKey(category),
        new HashSet<string>(StringComparer.Ordinal), new List<string>());

    /// <summary>The key a capture gives an element or a category; null for any other object.</summary>
    public string? KeyOf(object value) => _context.NodeKey(value);

    /// <summary>The element or category that <see cref="KeyOf"/> gives this key; null when the document has none.</summary>
    public object? Find(string key) =>
        key.StartsWith(BuiltInRefs.CategoryPrefix, StringComparison.Ordinal) || key.StartsWith(CaptureContext.CategoryKeyPrefix, StringComparison.Ordinal)
            ? FindCategory(key)
            : _context.Document.GetElement(key);

    /// <summary>Compares keys and does not take the key apart: a name can hold any separator.</summary>
    private Category? FindCategory(string key)
    {
        foreach (var category in Held.Items<Category>(_context.Document.Settings.Categories))
        {
            var top = CaptureContext.CategoryKey(category);
            if (top == key) return category;

            // A built-in subcategory's key does not name its parent.
            if (key.StartsWith(CaptureContext.CategoryKeyPrefix, StringComparison.Ordinal)
                && !key.StartsWith(CaptureContext.CategoryKeyPrefix + top + "/", StringComparison.Ordinal)) continue;

            foreach (var sub in Held.Items<Category>(Held.Call(category, c => c.SubCategories)))
            {
                if (CaptureContext.CategoryKey(sub) == key) return sub;
            }
        }

        return null;
    }

    /// <summary>A value that is not an element, such as a curve.</summary>
    public ValueNode ReadValue(object value) => _walker.Walk(value);
}
