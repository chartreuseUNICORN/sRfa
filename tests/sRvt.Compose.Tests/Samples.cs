namespace sRvt.Compose.Tests;

internal static class Samples
{
    internal const string Db = "Autodesk.Revit.DB.";
    internal const string Lines = "BuiltInCategory.OST_Lines";

    /// <summary>A class for tests of the engine alone, where the real classes' own rules would be in the way.</summary>
    internal const string Thing = "Test.Thing";

    /// <summary><c>Needs</c> is a construction member of a <see cref="Thing"/>; <c>Uses</c> is not.</summary>
    internal static readonly IReadOnlyList<SupportRow> Rows =
    [
        new SupportRow("thing", Thing, SupportLevel.Supported) { ConstructionMembers = ["Needs"] },
        new SupportRow("limited", "Test.Limited", SupportLevel.SupportedWithLimitations) { Limitations = ["no colour"] }
    ];

    internal static DocumentCapture Capture(params (string Key, Node Node)[] nodes) =>
        new() { Source = "Source", Nodes = nodes.ToDictionary(n => n.Key, n => n.Node) };

    internal static DocumentCapture Capture((string Key, Node Node)[] nodes, params (string Key, Node Node)[] more) => Capture([.. nodes, .. more]);

    internal static (string, Node) Item(string key, string[]? needs = null, string[]? uses = null, int size = 1) => (key, new Node
    {
        Class = Thing,
        Name = key,
        Members =
        {
            ["UniqueId"] = ValueNode.FromString(key),
            ["Size"] = ValueNode.FromInteger(size),
            ["Needs"] = Refs(needs),
            ["Uses"] = Refs(uses)
        }
    });

    internal static (string, Node) Level(string key, string name, double elevation = 10) => (key, new Node
    {
        Class = Db + "Level",
        Category = "OST_Levels",
        Name = name,
        Members =
        {
            ["UniqueId"] = ValueNode.FromString(key),
            ["Name"] = ValueNode.FromString(name),
            ["Elevation"] = ValueNode.FromDouble(elevation)
        },
        Parameters =
        {
            new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "DATUM_TEXT", StorageType = "String", Value = ValueNode.FromString(name) }
        }
    });

    internal static (string, Node) LevelOfType(string key, string name, string type)
    {
        var level = Level(key, name);
        level.Item2.Members["GetTypeId"] = ValueNode.FromRef(type);
        return level;
    }

    internal static (string, Node) LevelType(string key, string name) => (key, new Node
    {
        Class = Db + "LevelType",
        Category = "OST_Levels",
        Name = name,
        Members = { ["Name"] = ValueNode.FromString(name), ["FamilyName"] = ValueNode.FromString("Level") },
        Parameters = { new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "LINE_PEN", StorageType = "Integer", Value = ValueNode.FromInteger(1) } }
    });

    internal static (string, Node) LinePattern(string key, string name) => (key, new Node
    {
        Class = Db + "LinePatternElement",
        Name = name,
        Members =
        {
            ["Name"] = ValueNode.FromString(name),
            ["GetLinePattern"] = ValueNode.FromObject(Db + "LinePattern", new Dictionary<string, ValueNode> { ["Name"] = ValueNode.FromString(name) })
        }
    });

    internal static (string, Node) Material(string key, string name) => (key, new Node { Class = Db + "Material", Category = "OST_Materials", Name = name });

    internal static (string, Node) View(string key, string className, string viewType, bool template, params string[] filters) => (key, new Node
    {
        Class = Db + className,
        Category = "OST_Views",
        Name = key,
        Members =
        {
            ["IsTemplate"] = ValueNode.FromBool(template),
            ["ViewType"] = ValueNode.FromEnum(Db + "ViewType", viewType),
            ["GetFilters"] = Refs(filters)
        }
    });

    internal static (string, Node) Filter(string key, string name, string ruleTarget) => (key, new Node
    {
        Class = Db + "ParameterFilterElement",
        Name = name,
        Members =
        {
            ["GetCategories"] = ValueNode.FromList([ValueNode.FromRef("BuiltInCategory.OST_Walls")], ordered: false),
            ["GetElementFilter"] = ValueNode.FromObject(Db + "ElementParameterFilter",
                new Dictionary<string, ValueNode> { ["GetRules"] = Refs([ruleTarget]) })
        }
    });

    /// <summary>A line style as captured: a subcategory, a walked projection style and a cut style that is only a stub.</summary>
    internal static (string, Node)[] LineStyle(string name, string pattern = "BuiltInLinePattern.Solid")
    {
        var category = $"Category:{Lines}/{name}";
        return
        [
            (category, new Node
            {
                Class = Db + "Category",
                Name = name,
                Members =
                {
                    ["Name"] = ValueNode.FromString(name),
                    ["Parent"] = ValueNode.FromRef(Lines),
                    ["GetGraphicsStyle"] = ValueNode.FromMap(new Dictionary<string, ValueNode>
                    {
                        ["Projection"] = ValueNode.FromRef(name + "-projection"),
                        ["Cut"] = ValueNode.FromRef(name + "-cut")
                    }),
                    ["GetLinePatternId"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { ["Projection"] = ValueNode.FromRef(pattern) })
                }
            }),
            (name + "-projection", new Node
            {
                Class = Db + "GraphicsStyle",
                Name = name,
                Members =
                {
                    ["GraphicsStyleCategory"] = ValueNode.FromRef(category),
                    ["GraphicsStyleType"] = ValueNode.FromEnum(Db + "GraphicsStyleType", "Projection")
                }
            }),
            (name + "-cut", new Node { Class = Db + "GraphicsStyle", Name = name, Stub = true })
        ];
    }

    private static ValueNode Refs(string[]? keys) =>
        ValueNode.FromList((keys ?? []).Select(ValueNode.FromRef).ToList(), ordered: true);
}
