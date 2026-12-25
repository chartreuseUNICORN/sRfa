using System.Text.RegularExpressions;

namespace sRvt.Explorer;

/// <param name="Id">The short name that a filter uses.</param>
/// <param name="Text">Read from the first object to the second: "is in the space".</param>
/// <param name="Shown">Whether a graph shows it when nothing else is asked for. The others lead from nearly every object to the same few.</param>
internal sealed record RelationKind(string Id, string Text, bool Shown);

/// <summary>Sorts the references of a capture into kinds of relations.</summary>
/// <remarks>
/// A capture only says that a member of one object names another. What this means follows from the class at the other end,
/// or from the name of the member. Edges go from the part to the whole, from the dependent to what it depends on, so a
/// list that a system has of its elements gives the same edges as the elements that name their system.
/// The rules are data: a new class or member is a line in one of the two tables.
/// </remarks>
internal sealed partial class GraphRelations
{
    public const string Connection = "connection", Space = "space", Level = "level", View = "view", Phase = "phase", Other = "other";

    private const string Db = "Autodesk.Revit.DB.";

    public static readonly IReadOnlyList<RelationKind> Kinds =
    [
        new("host", "is hosted by, or part of", true),
        new(Connection, "is connected to", true),
        new("system", "belongs to the system", true),
        new(Space, "is in the space, room or zone", true),
        new("group", "is in the group, assembly or option", true),
        new("annotates", "tags or measures", true),
        new(View, "is on the view or sheet", true),
        new(Level, "is on the level", true),
        new("type", "uses the type or family", true),
        new(Other, "refers to", true),
        new("material", "is made of", false),
        new(Phase, "is of the phase", false),
        new("category", "is of the category", false),
        new("style", "is drawn with or on", false),
        new("parameter", "uses the parameter", false)
    ];

    /// <summary>What a member means whatever it names. Reversed: the object that has the member is the whole.</summary>
    private static readonly Dictionary<string, (string Kind, bool Reversed)> ByMember = new(StringComparer.Ordinal)
    {
        ["AllRefs"] = (Connection, false),
        ["Host"] = ("host", false), ["HostFace"] = ("host", false), ["HostId"] = ("host", false), ["GetHostId"] = ("host", false), ["GetHostIds"] = ("host", false),
        ["HostElementId"] = ("host", false), ["SuperComponent"] = ("host", false), ["StackedWallOwnerId"] = ("host", false),
        ["GetStairs"] = ("host", false), ["HasRailings"] = ("host", false),
        ["GetSubComponentIds"] = ("host", true), ["GetStackedWallMemberIds"] = ("host", true), ["GetAssociatedRailings"] = ("host", true),
        ["GetStairsRuns"] = ("host", true), ["GetStairsLandings"] = ("host", true), ["GetStairsSupports"] = ("host", true),
        ["GetPanelIds"] = ("host", true), ["GetMullionIds"] = ("host", true), ["GetUGridLineIds"] = ("host", true), ["GetVGridLineIds"] = ("host", true),
        ["GetBeamIds"] = ("host", true), ["GetHandRails"] = ("host", true), ["GetAllElements"] = ("host", true), ["Profile"] = ("host", true),
        ["AssemblyInstanceId"] = ("group", false), ["GroupId"] = ("group", false),
        ["GetMemberIds"] = ("group", true), ["GetOriginalMemberIds"] = ("group", true), ["GetCopiedMemberIds"] = ("group", true),
        ["GetTaggedElementIds"] = ("annotates", false), ["GetTaggedReferences"] = ("annotates", false), ["References"] = ("annotates", false),
        ["TaggedLocalElementId"] = ("annotates", false), ["TaggedLocalRoomId"] = ("annotates", false),
        ["TaggedRoomId"] = ("annotates", false), ["TaggedSpaceId"] = ("annotates", false), ["TaggedAreaId"] = ("annotates", false),
        // Not every view that is named: a level names its plan, and a plan its template.
        ["OwnerViewId"] = (View, false), ["View"] = (View, false), ["ViewId"] = (View, false), ["SheetId"] = (View, false),
        // How high it goes is not where it is.
        ["UpperLimit"] = (Other, false),
        ["GetAllPlacedViews"] = (View, true), ["GetAllViewports"] = (View, true), ["GetDependentViewIds"] = (View, true)
    };

    /// <summary>Built-in parameters that name the level an object goes up to.</summary>
    private static readonly HashSet<string> TopLevels = new(StringComparer.Ordinal)
        { "WALL_HEIGHT_TYPE", "FAMILY_TOP_LEVEL_PARAM", "SCHEDULE_TOP_LEVEL_PARAM", "ROOM_UPPER_LEVEL", "STAIRS_TOP_LEVEL_PARAM" };

    /// <summary>The tag of a room names the room it tags, and is not in it.</summary>
    private const string SpaceTag = Db + "SpatialElementTag";

    /// <summary>
    /// What it means that an object of a class, or of one that derives from it, is named. The first that fits. Members: a
    /// reference the other way round means the same, so that what an object of the class names belongs to it.
    /// </summary>
    private static readonly (string Class, string Kind, bool Members)[] ByClass =
    [
        (Db + "MEPSystem", "system", true),
        (Db + "Mechanical.Zone", Space, true),
        (Db + "Zone", Space, true),
        (Db + "SpatialElement", Space, false),
        (Db + "Level", Level, false),
        (Db + "Family", "type", true),
        (Db + "ElementType", "type", false),
        (Db + "Phase", Phase, false),
        (Db + "PhaseFilter", "phase", false),
        (Db + "Material", "material", false),
        (Db + "AppearanceAssetElement", "material", false),
        (Db + "PropertySetElement", "material", false),
        (Db + "Category", "category", false),
        (Db + "GraphicsStyle", "style", false),
        (Db + "LinePatternElement", "style", false),
        (Db + "FillPatternElement", "style", false),
        (Db + "SketchPlane", "style", false),
        (Db + "SunAndShadowSettings", "style", false),
        (Db + "ParameterElement", "parameter", false),
        (Db + "Group", "group", false),
        (Db + "AssemblyInstance", "group", false),
        (Db + "DesignOption", "group", false)
    ];

    private readonly IReadOnlyDictionary<string, TypeDef> _types;
    private readonly Dictionary<string, (int Rule, HashSet<string> Line)> _classes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Kind, bool Reversed)?> _paths = new(StringComparer.Ordinal);

    /// <param name="types">What the capture says of its types. Null: only objects of exactly the classes in the table are recognised.</param>
    public GraphRelations(IReadOnlyDictionary<string, TypeDef>? types) => _types = types ?? new Dictionary<string, TypeDef>();

    /// <summary>What a reference means, and whether the edge goes against it.</summary>
    /// <param name="source">The class of the object that refers.</param>
    /// <param name="path">From where in it.</param>
    /// <param name="target">The class of the object it names.</param>
    /// <param name="targetKey">Its key, as a stub of a built-in category has no class.</param>
    public (string Kind, bool Reversed) Of(string? source, string path, string? target, string targetKey)
    {
        if (target is null && targetKey.StartsWith("BuiltInCategory.", StringComparison.Ordinal))
            return ("category", false);
        if (!_paths.TryGetValue(path, out var known))
            _paths.Add(path, known = MeaningOf(path));
        var (from, to) = (Class(source).Rule, Class(target).Rule);

        // A level is a host too, and a connector is connected to its system as well as to its neighbour.
        if (known is { } meaning && !(meaning.Kind == "host" && Rule(to) is (Level or "type")) && !(meaning.Kind == Connection && (Rule(from) == "system" || Rule(to) == "system")))
            return meaning;
        if (Rule(to) == Space && Is(source, SpaceTag))
            return ("annotates", false);
        // The more telling of the two ends is the one that comes first in the table.
        if (from >= 0 && ByClass[from].Members && (to < 0 || from < to))
            // Of its own kind are its parts, and what no rule tells more of; a system names its type and its level too.
            return to < 0 || Rule(to) == Rule(from) ? (ByClass[from].Kind, true) : (ByClass[to].Kind, false);
        if (to >= 0)
            return (ByClass[to].Kind, false);
        return (Other, false);
    }

    private static string? Rule(int at) => at < 0 ? null : ByClass[at].Kind;

    /// <summary>Whether a class is another or derives from it.</summary>
    public bool Is(string? name, string above) => name is not null && Class(name).Line.Contains(above);

    /// <summary>A class and all it derives from, as far as the capture records it.</summary>
    public IReadOnlySet<string> Line(string? name) => Class(name).Line;

    /// <summary>A path without the places in lists and the keys of maps, so that equal members of equal objects have one text.</summary>
    public static string Pattern(string path) => Places().Replace(path, m => m.Value[1] == '\'' ? "[*]" : "[]");

    private static (string, bool)? MeaningOf(string path)
    {
        if (path.StartsWith("parameters['builtIn:", StringComparison.Ordinal))
            return TopLevels.Contains(path["parameters['builtIn:".Length..].Split('\'')[0]) ? (Other, false) : null;

        // The outermost member that says something: AllRefs in ConnectorManager.Connectors[0].AllRefs[1].Owner.
        foreach (var member in Pattern(path).Split('.'))
        {
            var end = member.IndexOf('[');
            if (ByMember.TryGetValue(end < 0 ? member : member[..end], out var meaning))
                return meaning;
        }

        return null;
    }

    private (int Rule, HashSet<string> Line) Class(string? name)
    {
        name ??= "";
        if (_classes.TryGetValue(name, out var known))
            return known;

        var line = new HashSet<string>(StringComparer.Ordinal);
        for (var at = name; !string.IsNullOrEmpty(at) && line.Add(at);)
            at = _types.GetValueOrDefault(at)?.Base;
        known = (Array.FindIndex(ByClass, rule => line.Contains(rule.Class)), line);
        _classes.Add(name, known);
        return known;
    }

    [GeneratedRegex(@"\[(?:\d+|'(?:[^'\\]|\\.)*')\]")]
    private static partial Regex Places();
}
