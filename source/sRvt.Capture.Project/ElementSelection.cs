using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt.Capture.Project;

/// <summary>The rule of <see cref="ScopeSelection"/>. Revit-free, so that it is tested headlessly.</summary>
internal sealed class ElementSelection
{
    private readonly HashSet<string>? _classes;
    private readonly HashSet<string>? _categories;
    private readonly HashSet<string>? _views;
    private readonly HashSet<string>? _uniqueIds;

    /// <param name="selection">What to select.</param>
    /// <param name="category">The canonical spelling of a category name, which may have several.</param>
    /// <param name="inViews">The UniqueIds of what the views show. Called only when there is a list of views.</param>
    public ElementSelection(ScopeSelection selection, Func<string, string> category, Func<IEnumerable<string>> inViews)
    {
        _classes = Set(selection.Classes?.Select(ScopeManifest.FullClassName));
        _categories = Set(selection.Categories?.Select(category));
        _views = selection.Views is null ? null : Set(selection.Views.Concat(inViews()));
        _uniqueIds = Set(selection.UniqueIds);
    }

    /// <param name="uniqueId">The element's UniqueId.</param>
    /// <param name="type">Its runtime class.</param>
    /// <param name="category">Reads the name of its category, null without a built-in one.</param>
    public bool Contains(string uniqueId, Type type, Func<string?> category) =>
        (_uniqueIds is null || _uniqueIds.Contains(uniqueId))
        && (_views is null || _views.Contains(uniqueId))
        && (_classes is null || Bases(type).Any(t => _classes.Contains(t.FullName!)))
        && (_categories is null || (category() is { } name && _categories.Contains(name)));

    /// <summary>Whether a class list may name the type. Any other would select nothing.</summary>
    public static bool IsElementClass(Type? type, Type element) => type is not null && element.IsAssignableFrom(type);

    /// <summary>Whether the text is the name of a value, and not a number, a list of names or <c>INVALID</c>.</summary>
    public static bool IsCategoryName<TCategory>(string name) where TCategory : struct, Enum =>
        name != "INVALID" && Enum.IsDefined(typeof(TCategory), name);

    private static IEnumerable<Type> Bases(Type type)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
            yield return t;
    }

    private static HashSet<string>? Set(IEnumerable<string>? items) =>
        items is null ? null : new HashSet<string>(items, StringComparer.Ordinal);
}
