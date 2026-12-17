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

    /// <summary>Negative ids that are neither a BuiltInCategory, a BuiltInParameter nor a built-in line pattern.</summary>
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

    private static string? BuiltInName(Type enumType, long value, long invalid) =>
        value == invalid ? null : CanonicalEnumName(enumType, value);

    /// <summary>Per enum type: each defined value's canonical name. Built once per type, on first use.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Dictionary<long, string>> CanonicalNames = new();

    /// <summary>
    /// The one name this capture writes for an enum value: the <b>ordinal-smallest</b> of the
    /// member names that share it, or null when no member has the value. Revit enums alias values
    /// (on 2024, 24 <c>BuiltInParameter</c> values have more than one name, e.g. -1001301 is
    /// <c>CASEWORK_WIDTH</c>, <c>DOOR_WIDTH</c>, <c>FAMILY_WIDTH_PARAM</c>, ...), and
    /// <c>Enum.ToString</c> does not specify which alias it returns.
    /// </summary>
    public static string? CanonicalEnumName(Type enumType, long value)
    {
        var names = CanonicalNames.GetOrAdd(enumType, type =>
        {
            var map = new Dictionary<long, string>();
            foreach (var field in type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                var fieldValue = Convert.ToInt64(field.GetRawConstantValue(), System.Globalization.CultureInfo.InvariantCulture);
                if (!map.TryGetValue(fieldValue, out var existing) || string.CompareOrdinal(field.Name, existing) < 0)
                    map[fieldValue] = field.Name;
            }

            return map;
        });

        return names.TryGetValue(value, out var name) ? name : null;
    }

    /// <summary>
    /// <see cref="CanonicalEnumName(Type, long)"/> for a boxed enum; an undefined value (a flags
    /// combination, say) falls back to <c>ToString</c>, which is then the only spelling there is.
    /// </summary>
    public static string EnumName(Enum value)
    {
        var type = value.GetType();
        var underlying = Enum.GetUnderlyingType(type);
        // A ulong above long.MaxValue has no long form; no Revit enum has one.
        if (underlying == typeof(ulong) && Convert.ToUInt64(value, System.Globalization.CultureInfo.InvariantCulture) > long.MaxValue)
            return value.ToString();

        return CanonicalEnumName(type, Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)) ?? value.ToString();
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
    /// An ElementId: invalid → <c>null</c>; a built-in category, parameter or line pattern → its built-in ref;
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

            var linePattern = BuiltInLinePatternName(id);
            if (linePattern is not null)
                return ValueNode.FromRef(BuiltInRefs.LinePattern(linePattern));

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

    private readonly Dictionary<long, string?> _linePatternNames = new();

    /// <summary>
    /// A built-in line pattern's member for <see cref="BuiltInRefs.LinePattern"/>, or null when the
    /// negative id is not one. The solid pattern is named by the API itself
    /// (<see cref="LinePatternElement.GetSolidPatternId"/>; <c>GetLinePattern</c> returns null for
    /// it, measured on 2024). The rest are named by <see cref="LinePatternElement.GetLinePattern(Document, ElementId)"/>'s
    /// <see cref="LinePattern.Name"/>, with every character outside <c>[A-Za-z0-9_]</c> written as
    /// <c>_</c>. That name is the UI's, so it may differ by UI language, like category names.
    /// </summary>
    private string? BuiltInLinePatternName(ElementId id)
    {
        var value = IdValue(id);
        if (_linePatternNames.TryGetValue(value, out var cached))
            return cached;

        string? name = null;
        try
        {
            if (value == IdValue(LinePatternElement.GetSolidPatternId()))
                name = "Solid";
            else if (LinePatternElement.GetLinePattern(Document, id)?.Name is { Length: > 0 } patternName)
                name = Identifier(patternName);
        }
        catch (Exception)
        {
            // Not a line pattern id.
        }

        _linePatternNames[value] = name;
        return name;
    }

    private static string Identifier(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_'))
                chars[i] = '_';
        }

        var result = new string(chars);
        return result[0] >= '0' && result[0] <= '9' ? "_" + result : result;
    }

    private static ValueNode RawId(long value) =>
        ValueNode.FromObject("Autodesk.Revit.DB.ElementId", new Dictionary<string, ValueNode>(StringComparer.Ordinal)
        {
            ["Value"] = ValueNode.FromInteger(value)
        });

}
