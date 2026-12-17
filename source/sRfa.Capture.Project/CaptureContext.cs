using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace sRfa.Capture.Project;

/// <summary>
/// Per-capture identity state: how an <see cref="Element"/>, a <see cref="Category"/> or an
/// <see cref="ElementId"/> is named in the capture, and every element and category reached along
/// the way, so the envelope can give each reached-but-not-rooted target a stub node and every
/// <c>ref</c> resolves.
/// </summary>
internal sealed class CaptureContext
{
    /// <summary>Key prefix of a category that has no <c>BuiltInCategory</c> (a user subcategory).</summary>
    public const string CategoryKeyPrefix = "Category:";

    public CaptureContext(Document document)
    {
        Document = document;
    }

    public Document Document { get; }

    /// <summary>Elements reached as values, by UniqueId.</summary>
    public Dictionary<string, Element> ReachedElements { get; } = new(StringComparer.Ordinal);

    /// <summary>Categories reached as values, by key.</summary>
    public Dictionary<string, Category> ReachedCategories { get; } = new(StringComparer.Ordinal);

    /// <summary>Positive ids that resolved to neither an element nor a category.</summary>
    public int UnresolvedIds { get; set; }

    /// <summary>Negative ids that are neither a BuiltInCategory nor a BuiltInParameter.</summary>
    public int UnnamedNegativeIds { get; set; }

    public static long IdValue(ElementId id)
    {
#if REVIT2024_OR_GREATER
        return id.Value;
#else
        return id.IntegerValue;
#endif
    }

    /// <summary>The BuiltInCategory member name of a category id, or null when it has none.</summary>
    public static string? BuiltInCategoryName(ElementId id)
    {
        var value = IdValue(id);
        if (value >= 0)
            return null;

        return BuiltInName(typeof(BuiltInCategory), value, (long)BuiltInCategory.INVALID);
    }

    public static string? BuiltInParameterName(long value)
    {
        if (value >= 0)
            return null;

        return BuiltInName(typeof(BuiltInParameter), value, (long)BuiltInParameter.INVALID);
    }

    /// <summary>
    /// Enum.ToObject rather than a cast to int: <c>Enum.IsDefined</c> throws ArgumentException when
    /// the value's type is not the enum's underlying type, and that differs across Revit versions
    /// (measured on 2024, where an int argument threw for both enums).
    /// </summary>
    private static string? BuiltInName(Type enumType, long value, long invalid)
    {
        if (value == invalid)
            return null;

        var member = Enum.ToObject(enumType, value);
        return Enum.IsDefined(enumType, member) ? member.ToString() : null;
    }

    /// <summary>
    /// A category's node key: <c>BuiltInCategory.X</c> when it has one, else
    /// <c>Category:&lt;parent key&gt;/&lt;name&gt;</c> (plan: "keyed by BuiltInCategory or parent/name").
    /// </summary>
    public static string CategoryKey(Category category)
    {
        var builtIn = BuiltInCategoryName(category.Id);
        if (builtIn is not null)
            return BuiltInRefs.Category(builtIn);

        Category? parent = null;
        try
        {
            parent = category.Parent;
        }
        catch (Exception)
        {
            // A category whose parent cannot be read is keyed as top-level.
        }

        return CategoryKeyPrefix + (parent is null ? "" : CategoryKey(parent)) + "/" + category.Name;
    }

    /// <summary>The node boundary: an element or a category reached as a value becomes a ref.</summary>
    public string? NodeKey(object value)
    {
        switch (value)
        {
            case Element element:
                var uniqueId = element.UniqueId;
                ReachedElements[uniqueId] = element;
                return uniqueId;

            case Category category:
                var key = CategoryKey(category);
                ReachedCategories[key] = category;
                return key;

            default:
                return null;
        }
    }

    /// <summary>
    /// An ElementId: invalid → <c>null</c>; a built-in category or parameter → its built-in ref;
    /// an element → a ref to its UniqueId; a category → a ref to its key; anything else → an
    /// <c>ElementId</c> object carrying the raw value, counted in the warnings.
    /// </summary>
    public ValueNode EncodeId(ElementId id)
    {
        if (id == ElementId.InvalidElementId)
            return ValueNode.Null();

        var value = IdValue(id);
        if (value < 0)
        {
            var category = BuiltInCategoryName(id);
            if (category is not null)
                return ValueNode.FromRef(BuiltInRefs.Category(category));

            var parameter = BuiltInParameterName(value);
            if (parameter is not null)
                return ValueNode.FromRef(BuiltInRefs.Parameter(parameter));

            UnnamedNegativeIds++;
            return RawId(value);
        }

        // A user subcategory's id is also the id of an element whose runtime class is the base
        // Element (measured on Snowdon Towers: "Hidden Faces", "Stick Symbols"). The category is
        // the meaningful target, so a category wins over a plain Element.
        var element = Document.GetElement(id);
        if (element is not null && element.GetType() != typeof(Element))
            return ValueNode.FromRef(NodeKey(element)!);

        var reachedCategory = Category.GetCategory(Document, id);
        if (reachedCategory is not null)
            return ValueNode.FromRef(NodeKey(reachedCategory)!);

        if (element is not null)
            return ValueNode.FromRef(NodeKey(element)!);

        UnresolvedIds++;
        return RawId(value);
    }

    private static ValueNode RawId(long value) =>
        ValueNode.FromObject("Autodesk.Revit.DB.ElementId", new Dictionary<string, ValueNode>(StringComparer.Ordinal)
        {
            ["Value"] = ValueNode.FromInteger(value)
        });

}
