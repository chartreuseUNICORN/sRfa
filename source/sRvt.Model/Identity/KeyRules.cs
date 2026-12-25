// Revit-FREE, like every file in this assembly (see FamilyModel.cs): Revit classes, members and
// parameters are named here by strings only.
using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt.Identity;

/// <summary>What a rule can read: the node, its key, and the categories whose styles refer to it.</summary>
internal sealed record KeySource(string NodeKey, Node Node, IReadOnlyList<StyleOwner> StyleOwners);

/// <summary>One category's claim on a graphics style.</summary>
internal sealed record StyleOwner(string Category, string StyleType);

/// <summary>
/// One part of a key beyond class, category and name. <paramref name="Read"/> returns null when
/// the capture lacks it, and the node then falls back with <paramref name="Missing"/> as the reason.
/// </summary>
internal sealed record KeyQualifier(string Missing, Func<KeySource, string?> Read);

/// <summary>How the objects of one class are identified. <paramref name="ByName"/> false leaves the name out of the key.</summary>
internal sealed record KeyRule(bool ByName, params KeyQualifier[] Qualifiers)
{
    /// <summary>
    /// What built-in object the node is, from a value that does not depend on the language; empty for
    /// any other. It takes the place of the name, which Revit translates.
    /// </summary>
    public KeyQualifier? BuiltIn { get; init; }
}

/// <summary>
/// The table of classes a <see cref="LogicalKeyKind.Named"/> key can identify. To add a class, add
/// a row: <see cref="CaptureKeyIndex"/> has no branch per class.
/// </summary>
/// <remarks>
/// <para>
/// A class belongs here when Revit keeps its names unique, or nearly: an occasional repeat is
/// reported as a duplicate. Do not add a class whose elements are placed; their name is usually
/// their type's. Types need no row, because their family name marks them; a row leaves that name out.
/// </para>
/// <para>
/// Chosen from the Snowdon Towers HVAC capture. <c>Level</c>, <c>Family</c>, <c>GlobalParameter</c>
/// and <c>SelectionFilterElement</c> do not occur in it, so their rows are unproven on real data.
/// </para>
/// </remarks>
internal static class KeyRules
{
    private const string Db = "Autodesk.Revit.DB.";

    /// <summary>The map member of a category node that refers to its graphics styles, keyed by style type.</summary>
    public const string StyleOwnerMember = "GetGraphicsStyle";

    /// <summary>Key prefix of a category with no built-in name; the project capture writes <c>Category:parent/name</c>.</summary>
    private const string UserCategoryPrefix = "Category:";

    public static IReadOnlyDictionary<string, KeyRule> ByClass { get; } = new Dictionary<string, KeyRule>(StringComparer.Ordinal)
    {
        // Name alone.
        [Db + "AppearanceAssetElement"] = new(ByName: true),
        [Db + "GlobalParameter"] = new(ByName: true),
        [Db + "Level"] = new(ByName: true),
        [Db + "LinePatternElement"] = new(ByName: true),
        [Db + "Material"] = new(ByName: true),
        [Db + "ParameterFilterElement"] = new(ByName: true),
        [Db + "Phase"] = new(ByName: true),
        [Db + "ProjectLocation"] = new(ByName: true),
        [Db + "SelectionFilterElement"] = new(ByName: true),
        [Db + "Workset"] = new(ByName: true),

        // Types of a system family, whose name Revit translates. Only for a class with one such family,
        // because the class then says as much (seen in Revit 2024, not documented). WallType has
        // several and keeps its family name.
        [Db + "LevelType"] = new(ByName: true,
            new KeyQualifier("the type's category is not captured", NodeCategory)),
        [Db + "TextNoteType"] = new(ByName: true),

        // A document has one of each (one BasePoint per category), and the name is localized.
        [Db + "BasePoint"] = new(ByName: false),
        [Db + "Document"] = new(ByName: false),
        [Db + "ProjectInfo"] = new(ByName: false),
        [Db + "Units"] = new(ByName: false),

        // "Medium Lines" exists under two parents. Built-in categories never get here.
        [Db + "Category"] = new(ByName: true,
            new KeyQualifier("the category's node key does not give its parent", UserCategoryParent)),

        // Two families of different categories may share a name.
        [Db + "Family"] = new(ByName: true,
            new KeyQualifier("the family's category is not captured",
                s => Member("FamilyCategory")(s) ?? Member("Category")(s) ?? NodeCategory(s))),

        [Db + "FillPatternElement"] = new(ByName: true,
            new KeyQualifier("the pattern's Target (drafting or model) is not captured", Member("GetFillPattern", "Target")))
        {
            BuiltIn = new KeyQualifier("the pattern's IsSolidFill is not captured",
                s => Value(s, "GetFillPattern", "IsSolidFill")?.AsBool is { } solid ? (solid ? "solid" : "") : null)
        },

        // The projection and cut styles share a name, which only repeats the category's, localized.
        // A stub has neither member, so both are then taken from the category that refers to it.
        [Db + "GraphicsStyle"] = new(ByName: false,
            new KeyQualifier("neither the style nor exactly one category says which category it belongs to",
                s => Member("GraphicsStyleCategory")(s) ?? SoleOwner(s)?.Category),
            new KeyQualifier("neither the style nor exactly one category says which style type it is",
                s => Member("GraphicsStyleType")(s) ?? SoleOwner(s)?.StyleType)),

        // A material's two assets often share a name, and no member says which one this is. The
        // parameter present agreed with how materials refer to all 35 referenced Snowdon assets.
        [Db + "PropertySetElement"] = new(ByName: true,
            new KeyQualifier("the capture does not tell whether the asset is structural or thermal",
                WhichParameter(("PHY_MATERIAL_PARAM_YOUNG_MOD1", "structural"), ("THERMAL_MATERIAL_PARAM_EMISSIVITY", "thermal"))))
    };

    /// <summary>
    /// Type classes that cover many categories, so that a type key without a category is not
    /// enough. Other type classes stand for one kind of object, and some have no category at all.
    /// </summary>
    public static IReadOnlyCollection<string> TypesNeedingCategory { get; } =
        new HashSet<string>(StringComparer.Ordinal) { Db + "FamilySymbol" };

    /// <summary>The text of a string, enum or ref value; null when it is absent, empty or could not be read.</summary>
    public static string? Text(ValueNode? value)
    {
        var text = value?.Kind switch
        {
            ValueKinds.String or ValueKinds.Enum => value.AsString,
            ValueKinds.Ref => value.Ref,
            _ => null
        };

        return string.IsNullOrEmpty(text) ? null : text;
    }

    public static ValueNode? Find(Dictionary<string, ValueNode>? members, string name) =>
        members is not null && members.TryGetValue(name, out var value) ? value : null;

    // ---- readers the table is written with ----

    private static Func<KeySource, string?> Member(params string[] path) => source => Text(Value(source, path));

    private static ValueNode? Value(KeySource source, params string[] path)
    {
        var members = source.Node.Members;
        ValueNode? value = null;
        foreach (var name in path)
        {
            value = Find(members, name);
            members = value?.Members;
        }

        return value;
    }

    private static string? NodeCategory(KeySource source) =>
        string.IsNullOrEmpty(source.Node.Category) ? null : BuiltInRefs.Category(source.Node.Category!);

    private static StyleOwner? SoleOwner(KeySource source) =>
        source.StyleOwners.Count == 1 ? source.StyleOwners[0] : null;

    /// <summary>The label of the one parameter the node has; null when it has none of them or several.</summary>
    private static Func<KeySource, string?> WhichParameter(params (string Key, string Label)[] markers) => source =>
    {
        var present = markers
            .Where(m => source.Node.Parameters?.Any(p => p?.Kind == ParameterKinds.BuiltIn && p.Key == m.Key) == true)
            .ToList();
        return present.Count == 1 ? present[0].Label : null;
    };

    /// <summary>From the node key, because a stub has no <c>Parent</c> member. Empty for a top-level category.</summary>
    private static string? UserCategoryParent(KeySource source)
    {
        var suffix = "/" + source.Node.Name;
        var length = source.NodeKey.Length - UserCategoryPrefix.Length - suffix.Length;
        return length >= 0
               && source.NodeKey.StartsWith(UserCategoryPrefix, StringComparison.Ordinal)
               && source.NodeKey.EndsWith(suffix, StringComparison.Ordinal)
            ? source.NodeKey.Substring(UserCategoryPrefix.Length, length)
            : null;
    }
}
