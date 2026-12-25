using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt.Capture.Project;

/// <summary>One element of a <see cref="ModelInventory"/>.</summary>
public sealed class InventoryElement
{
    /// <param name="uniqueId">Its UniqueId.</param>
    /// <param name="type">Its runtime class.</param>
    /// <param name="isElementType">Whether it is a type and not an instance.</param>
    /// <param name="category">The <c>BuiltInCategory</c> name of its category, or null.</param>
    /// <param name="categoryLabel">The name Revit shows for the category, in the language of the user, or null.</param>
    public InventoryElement(string uniqueId, Type type, bool isElementType, string? category, string? categoryLabel)
    {
        UniqueId = uniqueId;
        Type = type;
        IsElementType = isElementType;
        Category = category;
        CategoryLabel = categoryLabel;
    }

    public string UniqueId { get; }
    public Type Type { get; }
    public bool IsElementType { get; }
    public string? Category { get; }
    public string? CategoryLabel { get; }
}

/// <summary>A class that a model has elements of.</summary>
public sealed class InventoryClass
{
    internal InventoryClass(Type type, int count, IReadOnlyList<string> categories)
    {
        FullName = type.FullName!;
        Name = type.Name;
        Count = count;
        Categories = categories;
    }

    public string FullName { get; }
    public string Name { get; }

    /// <summary>Elements that selecting the class selects, those of derived classes included.</summary>
    public int Count { get; }

    /// <summary>The names Revit shows for the categories of those elements, the most common first.</summary>
    public IReadOnlyList<string> Categories { get; }

    /// <summary>Whether every word of a search is in the class name or in one of the categories.</summary>
    public bool Matches(string search) =>
        search.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(word =>
            Contains(Name, word) || Categories.Any(c => Contains(c, word)));

    private static bool Contains(string text, string word) => text.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0;
}

/// <summary>
/// What a model has, for a person who chooses what to capture: enough of each element to select it, and nothing read
/// from it. <see cref="InventoryReader"/> makes one. Revit-free, so that what is chosen can be tested headlessly.
/// </summary>
public sealed class ModelInventory
{
    private readonly Type _element;
    private readonly IReadOnlyCollection<Type> _classes;
    private readonly Func<string, string?> _category;
    private readonly Func<IEnumerable<string>?> _activeView;
    private HashSet<string>? _inView;
    private bool _viewRead;

    /// <param name="elements">Every element, types included.</param>
    /// <param name="element">The class every element derives from.</param>
    /// <param name="classes">Every class of element the API has.</param>
    /// <param name="category">The canonical spelling of the name of a built-in category, or null for any other text.</param>
    /// <param name="activeView">The UniqueIds of what the active view shows, or null when it cannot say. Called at most once.</param>
    public ModelInventory(IReadOnlyList<InventoryElement> elements, Type element, IReadOnlyCollection<Type> classes,
        Func<string, string?> category, Func<IEnumerable<string>?> activeView)
    {
        Elements = elements;
        _element = element;
        _classes = classes;
        _category = category;
        _activeView = activeView;
        Classes = Build(elements);
    }

    /// <summary>
    /// For a choice that is made before any model is open: every class can be chosen, and what a query selects is not known.
    /// </summary>
    /// <param name="element">The class every element derives from.</param>
    /// <param name="classes">Every class of element the API has.</param>
    /// <param name="category">As for the other constructor.</param>
    public ModelInventory(Type element, IReadOnlyCollection<Type> classes, Func<string, string?> category)
        : this(Array.Empty<InventoryElement>(), element, classes, category, () => null)
    {
        HasModel = false;
        Classes = classes.Where(t => t != element).Select(t => new InventoryClass(t, 0, Array.Empty<string>()))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.FullName, StringComparer.Ordinal).ToList();
    }

    /// <summary>False when there is no model yet, so that a count of zero says nothing.</summary>
    public bool HasModel { get; } = true;

    public IReadOnlyList<InventoryElement> Elements { get; }

    /// <summary>
    /// The classes of the elements, by name. The base class itself is not one: selecting it would select everything.
    /// </summary>
    public IReadOnlyList<InventoryClass> Classes { get; }

    /// <summary>How many elements have only the base class, and so are in no class of <see cref="Classes"/>.</summary>
    public int Unclassified => Elements.Count(e => e.Type == _element);

    /// <summary>How many elements any of the classes selects, by full name.</summary>
    public int Count(ICollection<string> classes) => Elements.Count(e => Bases(e.Type).Any(t => classes.Contains(t.FullName!)));

    /// <summary>The classes a name can mean: a simple name, or one with any part of its namespace.</summary>
    internal IReadOnlyList<Type> FindClass(string name) =>
        _classes.Where(t => t.FullName == name || t.FullName!.EndsWith("." + name, StringComparison.Ordinal)).ToList();

    internal string? FindCategory(string name) => _category(name);

    /// <summary>Null when the active view cannot say what it shows.</summary>
    internal ISet<string>? InActiveView()
    {
        if (!_viewRead)
            _inView = _activeView() is { } shown ? new HashSet<string>(shown, StringComparer.Ordinal) : null;
        _viewRead = true;
        return _inView;
    }

    /// <summary>The class and those it derives from.</summary>
    internal static IEnumerable<Type> Bases(Type type)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
            yield return t;
    }

    private IReadOnlyList<InventoryClass> Build(IReadOnlyList<InventoryElement> elements)
    {
        var present = new HashSet<Type>(elements.Select(e => e.Type).Where(t => t != _element));
        var found = present.ToDictionary(t => t, _ => (Count: 0, Categories: new Dictionary<string, int>(StringComparer.Ordinal)));
        foreach (var element in elements)
        {
            foreach (var type in Bases(element.Type).Where(present.Contains))
            {
                var (count, categories) = found[type];
                if (element.CategoryLabel is { } label)
                    categories[label] = categories.TryGetValue(label, out var n) ? n + 1 : 1;
                found[type] = (count + 1, categories);
            }
        }

        return found
            .Select(f => new InventoryClass(f.Key, f.Value.Count, f.Value.Categories
                .OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Key).ToList()))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.FullName, StringComparer.Ordinal).ToList();
    }
}
