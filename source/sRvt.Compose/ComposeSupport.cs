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

    /// <summary>Every document has one, so it can be updated but never created.</summary>
    public bool OnlySetInPlace { get; init; }

    /// <summary>Tells kinds of one class apart; null when the class is enough.</summary>
    internal Func<Node, bool>? Applies { get; init; }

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
/// <b>No row has been tested in Revit.</b> The levels come from issue 21, which took them from the
/// API documentation for 2022 to 2026.
/// </para>
/// <para>
/// How filters, categories, graphics styles and project information are recorded was taken from the
/// capture code. <b>The default scope manifest has no root for levels or views</b>, so a level is in
/// a capture only as a stub or for its geometry, without the values needed to create it, and the
/// view rows rest on the API's property names (<c>IsTemplate</c>, <c>ViewType</c>, <c>GenLevel</c>,
/// <c>Definition</c>), which the walker would record as they are.
/// </para>
/// </remarks>
public static class ComposeSupport
{
    private const string Db = "Autodesk.Revit.DB.";
    private const string LinesCategory = BuiltInRefs.CategoryPrefix + "OST_Lines";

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

    /// <summary>The first row that fits a node decides.</summary>
    public static IReadOnlyList<SupportRow> Rows { get; } = new[]
    {
        new SupportRow("level", Db + "Level", SupportLevel.Supported),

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
            Applies = node => IsTemplate(node) == true
        };

    private static SupportRow View(string kind, string className, params string[] constructionMembers) =>
        new(kind, Db + className, SupportLevel.SupportedWithLimitations)
        {
            Limitations = ViewLimitations,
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
