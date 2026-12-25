using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt.Compose;

public enum SupportLevel
{
    Unsupported,

    /// <summary>Created, except for <see cref="SupportRow.Limitations"/> and whatever the read-back finds.</summary>
    SupportedWithLimitations,

    /// <summary>Created, and expected to read back the same for captured values.</summary>
    Supported
}

/// <summary>What Compose claims for one kind of object.</summary>
/// <param name="Kind">For people, e.g. <c>view template</c>.</param>
/// <param name="ClassName">As in <see cref="Node.Class"/>; null when the class is not known and the row goes by something else.</param>
public sealed record SupportRow(string Kind, string? ClassName, SupportLevel Level)
{
    /// <summary>Why it is unsupported; null otherwise.</summary>
    public string? Reason { get; init; }

    /// <summary>What is not restored.</summary>
    public IReadOnlyList<string> Limitations { get; init; } = Array.Empty<string>();

    /// <summary>
    /// The members whose references must exist before the object can be created, as dotted names,
    /// e.g. <c>Definition.CategoryId</c>; everything inside one counts. Any other reference is set
    /// afterwards, so it may be missing or part of a cycle.
    /// </summary>
    public IReadOnlyList<string> ConstructionMembers { get; init; } = Array.Empty<string>();

    /// <summary>
    /// The captured values that cannot be the same in another document, or must not be, each with the
    /// reason. They are not written, not compared, and what they refer to is not pulled in. A key is a
    /// member's name, <c>kind:key</c> of a parameter, or <see cref="Geometry"/>. What holds for every
    /// element is in <see cref="ComposeSupport.NeverComparable"/> instead.
    /// </summary>
    /// <remarks>A value that is here because Compose cannot set it must also be in <see cref="Limitations"/>, or the result would hide a loss.</remarks>
    public IReadOnlyDictionary<string, string> NotComparable { get; init; } = new Dictionary<string, string>();

    /// <summary>The key of a node's geometry in <see cref="NotComparable"/>.</summary>
    public const string Geometry = "geometry";

    /// <summary>Every document has one, so it can be updated but never created.</summary>
    public bool OnlySetInPlace { get; init; }

    /// <summary>
    /// Why asking for one still fails, though <see cref="Level"/> says what a composed one would be like. Null when
    /// Compose has a way to make it. It is still tried when asked for; <see cref="ComposeCatalog"/> does not offer it.
    /// </summary>
    public string? NoRoute { get; init; }

    /// <summary>Tells kinds of one class apart; null when the class is enough.</summary>
    internal Func<Node, bool>? Applies { get; init; }

    /// <summary>A copy of <paramref name="node"/> in which what is not comparable is <c>denied</c>, with its reason.</summary>
    internal Node Comparable(Node node) => new()
    {
        Class = node.Class,
        Category = node.Category,
        Name = node.Name,
        Stub = node.Stub,
        ElementId = node.ElementId,
        Members = (node.Members ?? new()).ToDictionary(m => m.Key, m => Comparable(m.Key, m.Value)!, StringComparer.Ordinal),
        Parameters = (node.Parameters ?? new()).Select(p => p is null ? null! : new ParameterEntry
        {
            Kind = p.Kind,
            Key = p.Key,
            StorageType = p.StorageType,
            Spec = p.Spec,
            Value = Comparable($"{p.Kind}:{p.Key}", p.Value),
            Display = p.Display
        }).ToList(),
        Geometry = WhyNotComparable(Geometry) is null ? node.Geometry : null
    };

    private ValueNode? Comparable(string key, ValueNode? value) =>
        WhyNotComparable(key) is { } reason ? ValueNode.Denied(reason) : value;

    private string? WhyNotComparable(string key) =>
        NotComparable.TryGetValue(key, out var reason) || ComposeSupport.NeverComparable.TryGetValue(key, out reason) ? reason : null;

    internal bool IsConstruction(string member) =>
        ConstructionMembers.Any(m => member == m || member.StartsWith(m + ".", StringComparison.Ordinal));
}

/// <summary>An object was asked for that Compose has no supported way to create or update.</summary>
public sealed class ComposeNotSupportedException : NotSupportedException
{
    public ComposeNotSupportedException(string? className, string sourceKey, string reason)
        : base($"Cannot compose '{sourceKey}' of class {className ?? "(none)"}: {reason}")
    {
        ClassName = className;
        SourceKey = sourceKey;
        Reason = reason;
    }

    public string? ClassName { get; }

    public string SourceKey { get; }

    public string Reason { get; }
}

/// <summary>The reviewed table of what can be composed. To support a kind of object, change its row.</summary>
/// <remarks>
/// <para>
/// <b>Tested in Revit 2024</b> with the check of <c>sRvt.Compose.Revit</c>: levels on 2026-12-18, and levels, level
/// types, text note types, line styles and line patterns on 2026-12-25. No other row has run in Revit. What they claim
/// comes from issue 21 and the API documentation for 2022 to 2026.
/// </para>
/// <para>
/// How filters, categories, graphics styles and project information are recorded was taken from the
/// capture code. Levels have a root since 2026-12-18; an older capture holds them only as stubs or for
/// their geometry, without the values needed to create them. <b>The default scope manifest has no root
/// for views</b>, so the view rows rest on the API's property names (<c>IsTemplate</c>, <c>ViewType</c>, <c>GenLevel</c>,
/// <c>Definition</c>), which the walker would record as they are.
/// </para>
/// </remarks>
public static class ComposeSupport
{
    private const string Db = "Autodesk.Revit.DB.";
    private const string LinesCategory = BuiltInRefs.CategoryPrefix + "OST_Lines";

    private const string PerView = "It is how the level looks in each view of the source, which Compose does not restore; see the limitation.";

    private static readonly string[] ViewLimitations =
    {
        "Read-only state is not restored, such as the reference to the sun settings and temporary view modes.",
        "What is placed in the view is not created with it."
    };

    private static readonly string[] TemplateLimitations =
    {
        "It is made from a view of the target, which must have a suitable one.",
        "Read-only state is not restored, such as the reference to the sun settings."
    };

    /// <summary>As <see cref="SupportRow.NotComparable"/>, for every kind of object. UniqueId and worksets are left out elsewhere.</summary>
    public static IReadOnlyDictionary<string, string> NeverComparable { get; } = new Dictionary<string, string>
    {
        ["GetValidTypes"] = "It lists the types the document happens to have.",
        ["GetSimilarTypes"] = "It lists the types the document happens to have.",
        ["CanHaveAnalyticalModel"] = "Revit 2023 removed it.",
        ["GetAnalyticalModel"] = "Revit 2023 removed it.",
        ["GetAnalyticalModelId"] = "Revit 2023 removed it.",
        [ParameterKinds.BuiltIn + ":IFC_GUID"] = "It identifies one object in IFC exports, so a second one must not have it.",
        [ParameterKinds.BuiltIn + ":IFC_TYPE_GUID"] = "It identifies one type in IFC exports, so a second one must not have it.",
        [ParameterKinds.BuiltIn + ":DESIGN_OPTION_PARAM"] = "It is the name of the option for display, and missing in a document without options. The member DesignOption holds the option itself.",
        [ParameterKinds.BuiltIn + ":EDITED_BY"] = "It says who is editing the object, not what the object is."
    };

    /// <summary>The first row that fits a node decides.</summary>
    public static IReadOnlyList<SupportRow> Rows { get; } = new[]
    {
        // ProjectElevation stays compared although it is read-only: it differs only when the two
        // documents measure from different origins, and then the level is at another height in the model.
        new SupportRow("level", Db + "Level", SupportLevel.SupportedWithLimitations)
        {
            Limitations = new[]
            {
                "How far its plane extends is not restored, nor its extents, bubbles and leaders in each view: the API sets them only through a view."
            },
            NotComparable = new Dictionary<string, string>
            {
                ["FindAssociatedPlanViewId"] = "It is a view that shows the level, found by searching the document; the level does not hold it.",
                ["IsBubbleVisibleInView"] = PerView,
                ["GetCurvesInView"] = PerView,
                ["GetDatumExtentTypeInView"] = PerView,
                ["GetLeader"] = PerView,
                ["BoundingBox"] = "It is how far the level's plane extends, which Compose does not restore; see the limitation.",
                [SupportRow.Geometry] = "It is how far the level's plane extends, which Compose does not restore; see the limitation."
            }
        },

        // A type is made by duplicating one of the target, so what cannot be set stays as it was in that one. A class
        // belongs here only when its captured state can be set, which its parameters hold for these two.
        new SupportRow("level type", Db + "LevelType", SupportLevel.SupportedWithLimitations)
        {
            Limitations = new[] { "Its level head is a type of a loaded family, which is not created: the target must have it." }
        },
        new SupportRow("text note type", Db + "TextNoteType", SupportLevel.SupportedWithLimitations)
        {
            Limitations = new[] { "Its leader arrowhead is a type that is not created: the target must have it." }
        },
        Unsupported("family type", Db + "FamilySymbol", "It comes with its family, so the family has to be loaded into the target."),
        // Imported drawings leave these behind (Revit 2024, the Golden Nugget sample).
        Unsupported("line pattern without segments", Db + "LinePatternElement", "It has no segments, and Revit refuses to create such a line pattern.") with
        {
            Applies = node => Member(node, "GetLinePattern")?.Members is { } pattern
                && pattern.TryGetValue("GetSegments", out var segments) && segments is { Kind: ValueKinds.List, Items: null or { Count: 0 } }
        },
        new SupportRow("line pattern", Db + "LinePatternElement", SupportLevel.Supported)
        {
            ConstructionMembers = new[] { "GetLinePattern" }
        },

        // Without the parameters its rules name, a filter would select other elements, so they are
        // needed to create it.
        new SupportRow("parameter filter", Db + "ParameterFilterElement", SupportLevel.Supported)
        {
            ConstructionMembers = new[] { "GetCategories", "GetElementFilter" }
        },

        // There is no line style class. It is recorded as a subcategory of Lines, which holds the
        // colour, weight and pattern, and as the graphics styles Revit makes with it.
        new SupportRow("line style", Db + "Category", SupportLevel.Supported)
        {
            ConstructionMembers = new[] { "Parent" },
            Applies = node => Member(node, "Parent")?.Ref == LinesCategory
        },
        new SupportRow("graphics style", CompanionObjects.Class, SupportLevel.Supported),

        new SupportRow("project information", Db + "ProjectInfo", SupportLevel.Supported) { OnlySetInPlace = true },
        Unsupported("phase", Db + "Phase", "The Revit API has no method that creates a phase."),
        Unsupported("design option", Db + "DesignOption", "The Revit API has no method that creates a design option."),

        Template("ViewPlan"),
        Template("ViewSection"),
        Template("View3D"),
        Template("ViewDrafting"),
        Template("ViewSheet"),
        Template("ViewSchedule"),
        Template("View"),

        View("plan view", "ViewPlan", "GetTypeId", "GenLevel"),
        // Elevations and details have this class too, and are created in other ways.
        View("section view", "ViewSection", "GetTypeId") with { Applies = node => IsTemplate(node) == false && ViewType(node) == "Section" },
        View("3D view", "View3D", "GetTypeId"),
        View("drafting view", "ViewDrafting", "GetTypeId"),
        View("sheet", "ViewSheet"),
        View("schedule", "ViewSchedule", "Definition.CategoryId"),
        Unsupported("legend view", Db + "View",
            "No method that creates a legend was found. Duplicating an existing legend is still to be tested.") with
        {
            Applies = node => IsTemplate(node) == false && ViewType(node) == "Legend"
        },

        // The API has no scope box class, and no capture shows which class one is recorded with.
        new SupportRow("scope box", null, SupportLevel.Unsupported)
        {
            Reason = "No class or creation method for scope boxes was found. Copying one needs the source document open, and is still to be tested.",
            Applies = node => node.Category == "OST_VolumeOfInterest" && node.Class != Db + "Category"
        }
    };

    /// <summary>The row for <paramref name="node"/>; an unsupported one when nothing has been declared.</summary>
    public static SupportRow Of(Node node) => Of(node, Rows);

    internal static SupportRow Of(Node node, IReadOnlyList<SupportRow> rows)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));

        return rows.FirstOrDefault(r => (r.ClassName is null || r.ClassName == node.Class) && r.Applies?.Invoke(node) != false)
               ?? Unsupported("undeclared", node.Class, rows.Any(r => r.ClassName is not null && r.ClassName == node.Class)
                   ? $"No support has been declared for this kind of {node.Class}."
                   : $"No support has been declared for class {node.Class ?? "(none)"}.");
    }

    private static SupportRow Unsupported(string kind, string? className, string reason) =>
        new(kind, className, SupportLevel.Unsupported) { Reason = reason };

    private static SupportRow Template(string className) =>
        new("view template", Db + className, SupportLevel.SupportedWithLimitations)
        {
            Limitations = TemplateLimitations,
            NoRoute = "A view template is made from a view of the target, and Compose cannot do that yet.",
            Applies = node => IsTemplate(node) == true
        };

    private static SupportRow View(string kind, string className, params string[] constructionMembers) =>
        new(kind, Db + className, SupportLevel.SupportedWithLimitations)
        {
            Limitations = ViewLimitations,
            NoRoute = "The method that creates it asks for something the capture has under another name, such as the view family type, and Compose cannot find that yet.",
            ConstructionMembers = constructionMembers,
            Applies = node => IsTemplate(node) == false
        };

    private static bool? IsTemplate(Node node) => Member(node, "IsTemplate")?.AsBool;

    private static string? ViewType(Node node) => Member(node, "ViewType")?.AsString;

    private static ValueNode? Member(Node node, string name) =>
        node.Members is not null && node.Members.TryGetValue(name, out var value) ? value : null;
}

/// <summary>
/// Graphics styles: Revit makes them together with their category and offers no way to make one
/// alone. The category refers to each, so even a stub can be followed back to it.
/// </summary>
internal static class CompanionObjects
{
    public const string Class = "Autodesk.Revit.DB.GraphicsStyle";

    private const string OwnerClass = "Autodesk.Revit.DB.Category";
    private const string OwnerMember = "GetGraphicsStyle";

    /// <summary>Companion key to the key of its one owner. One that several objects claim is left out.</summary>
    public static Dictionary<string, string> Owners(IReadOnlyDictionary<string, Node> nodes)
    {
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        var disputed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in nodes)
        {
            if (pair.Value?.Class != OwnerClass || pair.Value.Members is null
                || !pair.Value.Members.TryGetValue(OwnerMember, out var styles) || styles?.Entries is null)
            {
                continue;
            }

            foreach (var key in styles.Entries.Values.Select(v => v?.Ref).OfType<string>())
            {
                if (!nodes.TryGetValue(key, out var node) || node?.Class != Class) continue;

                if (owners.TryGetValue(key, out var other) && other != pair.Key)
                    disputed.Add(key);
                owners[key] = pair.Key;
            }
        }

        foreach (var key in disputed)
            owners.Remove(key);
        return owners;
    }
}
