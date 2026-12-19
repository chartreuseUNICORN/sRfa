using System.Collections.Generic;

namespace sRvt.Model.Tests.Identity;

/// <summary>
/// A small project with the same styles in every call but UniqueIds made from <c>seed</c>, shaped
/// like the nodes of a real capture: a line subcategory with a walked projection style and a cut
/// style that is only a stub, a filter, and a view template using them.
/// </summary>
internal static class StyleCapture
{
    internal const string Db = "Autodesk.Revit.DB.";

    internal const string Lines = "BuiltInCategory.OST_Lines";
    internal const string Hidden = "Category:BuiltInCategory.OST_Lines/MEP Hidden";

    internal static string Id(string seed, int number) => $"{seed}-0000-4000-8000-000000000000-{number:x8}";

    internal static DocumentCapture Create(string seed, string source)
    {
        string projection = Id(seed, 1), cut = Id(seed, 2), dash = Id(seed, 3), filter = Id(seed, 4),
            template = Id(seed, 5), level = Id(seed, 6), material = Id(seed, 7), type = Id(seed, 8),
            fill = Id(seed, 9);

        return new DocumentCapture
        {
            Source = source,
            Nodes =
            {
                [Lines] = new Node { Class = Db + "Category", Category = "OST_Lines", Name = "Lines", Stub = true },
                [Hidden] = new Node
                {
                    Class = Db + "Category",
                    Name = "MEP Hidden",
                    Members =
                    {
                        ["Parent"] = ValueNode.FromRef(Lines),
                        ["GetGraphicsStyle"] = ValueNode.FromMap(new Dictionary<string, ValueNode>
                        {
                            ["Projection"] = ValueNode.FromRef(projection),
                            ["Cut"] = ValueNode.FromRef(cut)
                        }),
                        ["GetLinePatternId"] = ValueNode.FromMap(new Dictionary<string, ValueNode>
                        {
                            ["Projection"] = ValueNode.FromRef(dash),
                            ["Cut"] = ValueNode.FromRef(BuiltInRefs.LinePattern("Solid"))
                        })
                    }
                },
                [projection] = new Node
                {
                    Class = Db + "GraphicsStyle",
                    Name = "MEP Hidden",
                    Members =
                    {
                        ["GraphicsStyleCategory"] = ValueNode.FromRef(Hidden),
                        ["GraphicsStyleType"] = ValueNode.FromEnum("Autodesk.Revit.DB.GraphicsStyleType", "Projection")
                    }
                },
                [cut] = new Node { Class = Db + "GraphicsStyle", Name = "MEP Hidden", Stub = true },
                [dash] = Named("LinePatternElement", null, "Dash Dot"),
                [filter] = new Node
                {
                    Class = Db + "ParameterFilterElement",
                    Name = "On level 1",
                    Members =
                    {
                        ["GetElementFilter"] = ValueNode.FromObject(Db + "ElementParameterFilter", new Dictionary<string, ValueNode>
                        {
                            ["GetRules"] = ValueNode.FromList(
                            [
                                ValueNode.FromObject(Db + "FilterElementIdRule", new Dictionary<string, ValueNode>
                                {
                                    ["GetRuleParameter"] = ValueNode.FromRef(BuiltInRefs.Parameter("LEVEL_PARAM")),
                                    ["RuleValue"] = ValueNode.FromRef(level)
                                })
                            ], ordered: true)
                        })
                    }
                },
                [template] = new Node
                {
                    Class = Db + "ViewPlan",
                    Category = "OST_Views",
                    Name = "Mechanical",
                    Members =
                    {
                        ["IsTemplate"] = ValueNode.FromBool(true),
                        ["ViewType"] = ValueNode.FromEnum("Autodesk.Revit.DB.ViewType", "FloorPlan"),
                        ["GetFilters"] = ValueNode.FromList([ValueNode.FromRef(filter)], ordered: true)
                    },
                    Parameters =
                    {
                        new ParameterEntry
                        {
                            Kind = ParameterKinds.Project,
                            Key = "Fill",
                            StorageType = "ElementId",
                            Value = ValueNode.FromRef(fill)
                        }
                    }
                },
                [level] = Named("Level", "OST_Levels", "Level 1"),
                [material] = Named("Material", "OST_Materials", "Steel | A36 \\ plate"),
                [type] = new Node
                {
                    Class = Db + "TextNoteType",
                    Name = "3/32\" Arial",
                    Members = { ["FamilyName"] = ValueNode.FromString("Text") }
                },
                [fill] = FillPattern("Diagonal", "Drafting")
            }
        };
    }

    internal static Node Named(string className, string? category, string? name) =>
        new() { Class = Db + className, Category = category, Name = name };

    internal static Node FillPattern(string name, string target, bool isSolid = false) => new()
    {
        Class = Db + "FillPatternElement",
        Name = name,
        Members =
        {
            ["GetFillPattern"] = ValueNode.FromObject(Db + "FillPattern",
                new Dictionary<string, ValueNode>
                {
                    ["Target"] = ValueNode.FromEnum("Autodesk.Revit.DB.FillPatternTarget", target),
                    ["IsSolidFill"] = ValueNode.FromBool(isSolid)
                })
        }
    };

    internal static DocumentCapture With(params (string Key, Node Node)[] nodes)
    {
        var capture = new DocumentCapture { Source = "Source" };
        foreach (var (key, node) in nodes)
            capture.Nodes[key] = node;
        return capture;
    }
}
