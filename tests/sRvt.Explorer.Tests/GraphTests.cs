using System.Globalization;

namespace sRvt.Explorer.Tests;

/// <summary>What the graph of a model has, over a capture made here: a floor with two rooms, the store in a notch of the L-shaped office.</summary>
public sealed class GraphTests : IDisposable
{
    private const string Db = "Autodesk.Revit.DB.";

    private readonly string _folder = Directory.CreateTempSubdirectory("srvt-graph-tests").FullName;
    private OpenCapture? _capture;

    public void Dispose()
    {
        _capture?.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("Wall", "GetTypeId", "WallType", "type", false)]
    [InlineData("Mechanical.Duct", "MEPSystem", "Mechanical.MechanicalSystem", "system", false)]
    [InlineData("Mechanical.MechanicalSystem", "DuctNetwork[3]", "Mechanical.Duct", "system", true)]
    [InlineData("Mechanical.MechanicalSystem", "GetTypeId", "Mechanical.MechanicalSystemType", "type", false)]
    [InlineData("Mechanical.Duct", "ConnectorManager.Connectors[0].AllRefs[1].Owner", "FamilyInstance", "connection", false)]
    [InlineData("Mechanical.MechanicalSystem", "ConnectorManager.Connectors[0].AllRefs[1].Owner", "FamilyInstance", "system", true)]
    [InlineData("FamilyInstance", "MEPModel.ConnectorManager.Connectors[0].AllRefs[1].Owner", "Mechanical.MechanicalSystem", "system", false)]
    [InlineData("FamilyInstance", "Host", "Wall", "host", false)]
    [InlineData("FamilyInstance", "Host", "Level", "level", false)]
    [InlineData("Wall", "CurtainGrid.GetPanelIds[0]", "FamilyInstance", "host", true)]
    [InlineData("Mechanical.Space", "Zone", "Mechanical.Zone", "space", false)]
    [InlineData("Mechanical.Zone", "Spaces[0]", "Mechanical.Space", "space", true)]
    [InlineData("Architecture.RoomTag", "Room", "Mechanical.Space", "annotates", false)]
    [InlineData("Architecture.RoomTag", "TaggedRoomId.HostElementId", "Mechanical.Space", "annotates", false)]
    [InlineData("Dimension", "References[0].ElementId", "Level", "annotates", false)]
    [InlineData("Family", "GetFamilySymbolIds[0]", "WallType", "type", true)]
    [InlineData("WallType", "Family", "Family", "type", false)]
    [InlineData("Family", "FamilyCategory", "Category", "category", false)]
    [InlineData("Mechanical.Space", "UpperLimit", "Level", "other", false)]
    [InlineData("Wall", "parameters['builtIn:WALL_HEIGHT_TYPE']", "Level", "other", false)]
    [InlineData("Wall", "parameters['builtIn:WALL_BASE_CONSTRAINT']", "Level", "level", false)]
    [InlineData("Level", "FindAssociatedPlanViewId", "ViewPlan", "other", false)]
    [InlineData("Dimension", "OwnerViewId", "ViewPlan", "view", false)]
    [InlineData("Wall", "Whatever['a.Host']", "Wall", "other", false)]
    public void A_reference_is_of_the_kind(string source, string path, string target, string kind, bool reversed)
    {
        var types = Bases.ToDictionary(b => Db + b.Key, b => new TypeDef { Base = Db + b.Value });

        new GraphRelations(types).Of(Db + source, path, Db + target, "key").Should().Be((kind, reversed));
    }

    [Fact]
    public void A_built_in_category_is_one_without_a_class_too() =>
        new GraphRelations(null).Of(Db + "MEPSystem", "Category", null, "BuiltInCategory.OST_DuctSystem").Should().Be(("category", false));

    /// <summary>Several requests ask at once, and most classes are first asked for by them.</summary>
    [Fact]
    public async Task Many_can_ask_at_once()
    {
        var nodes = string.Join(',', Enumerable.Range(1, 3000).Select(i => $$"""
            "{{Id(i)}}":{"class":"C{{i}}","name":"n"}
            """));
        var path = Path.Combine(_folder, "many.project.json");
        await File.WriteAllTextAsync(path, $$"""{"kind":"project","schemaVersion":1,"nodes":{ {{nodes}} } }""");
        _capture = OpenCapture.Open(path, new WorkFolder(Path.Combine(_folder, "own")));

        for (var round = 0; round < 10; round++)
        {
            var graph = ModelGraph.Of(_capture);
            Parallel.For(0, 8, _ => GraphQuery.OfClasses(graph, new GraphFilter(), 2000).Total.Should().Be(3000));
        }
    }

    private static readonly (double, double, double) Low = (0, 0, 0), High = (20, 20, 10);

    [Theory]
    [InlineData("\"faces\":null")]
    [InlineData("\"faces\":[null]")]
    [InlineData("\"edges\":null")]
    [InlineData("\"kind\":\"OpenShell\"")]
    public void A_solid_that_cannot_be_tested_leaves_the_box(string odd)
    {
        var name = odd[..odd.IndexOf(':')];
        var solid = System.Text.Json.Nodes.JsonNode.Parse(Prism([(0, 0), (10, 0), (10, 10), (0, 10)]))!["solids"]![0]!;
        solid[name.Trim('"')] = System.Text.Json.Nodes.JsonNode.Parse("{" + odd + "}")![name.Trim('"')]!?.DeepClone();
        var volume = Volume($$"""{"solids":[{{solid.ToJsonString()}}]}""");

        (volume.Exact, volume.Holds((15, 15, 5))).Should().Be((false, true));
    }

    [Fact]
    public void A_point_in_two_solids_of_a_space_is_in_it()
    {
        var one = Prism([(0, 0), (10, 0), (10, 10), (0, 10)])["{\"solids\":[".Length..^2];
        var volume = Volume($$"""{"solids":[{{one}},{{one}}]}""");

        (volume.Exact, volume.Holds((5, 5, 5)), volume.Holds((15, 15, 5))).Should().Be((true, true, false));
    }

    private static SpaceVolume Volume(string shape)
    {
        var geometry = new NodeGeometry { Shapes = [new PlacedShape { Shape = "s" }] };
        var blob = System.Text.Json.JsonSerializer.Deserialize<GeometryBlob>(shape, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        return SpaceVolume.Of("k", Low, High, geometry, _ => blob);
    }

    [Fact]
    public async Task What_both_ends_and_several_members_say_is_one_edge()
    {
        var graph = await Model();

        var edge = graph.Edges.Single(e => e.Kind == "system");
        (Name(graph, edge.From), Name(graph, edge.To)).Should().Be(("Duct", "Supply"));
        edge.Paths.Should().BeEquivalentTo("DuctNetwork[]", "MEPSystem");
        graph.Relations.Single(r => r.Id == "system").Should().Match<RelationCount>(r => r.Recorded == 1 && r.Computed == 0);
    }

    [Fact]
    public async Task What_a_parameter_repeats_without_its_meaning_is_left_out()
    {
        var graph = await Model();

        graph.Edges.Where(e => Name(graph, e.From) == "Lamp" && Name(graph, e.To) == "Duct").Select(e => e.Kind).Should().Equal("host");
    }

    /// <summary>The box of the L-shaped office holds the store, and only its solid tells them apart.</summary>
    [Fact]
    public async Task The_space_an_object_is_in_follows_from_the_solids_of_the_spaces()
    {
        var graph = await Model();

        Spaces(graph, "Lamp").Should().Equal(("Office", true));
        Spaces(graph, "Shelf").Should().Equal(("Store", true));
        Spaces(graph, "Duct").Should().Equal(("Office", true), ("Store", true));
        Spaces(graph, "Outside").Should().BeEmpty();
        // As recorded, though it stands in the store.
        Spaces(graph, "Recorded").Should().Equal(("Office", false));
        graph.Containment.Should().Be(new ContainmentCheck(Spaces: 2, Boxes: 0, Same: 0, Different: 1, Outside: 0, Added: 3, Levels: 5));
    }

    [Fact]
    public async Task Of_two_rooms_in_one_place_the_one_of_the_objects_phase_is_taken()
    {
        const string Space = "Mechanical.Space";
        var graph = await Open([Node(1, "Phase", "Existing"), Node(2, "Phase", "New"),
            Node(3, Space, "Old room", $"\"CreatedPhaseId\":{Ref(1)}", Box(0, 0, 0, 10, 10, 10)), Node(4, Space, "New room", $"\"CreatedPhaseId\":{Ref(2)}", Box(0, 0, 0, 20, 10, 10)),
            Node(5, "FamilyInstance", "New lamp", $"\"CreatedPhaseId\":{Ref(2)}", Box(4, 4, 4, 5, 5, 5)), Node(6, "FamilyInstance", "Lamp", "", Box(4, 4, 4, 5, 5, 5))], "");

        Spaces(graph, "New lamp").Should().Equal(("New room", true));
        Spaces(graph, "Lamp").Should().Equal(("Old room", true));
        graph.Containment.Boxes.Should().Be(2);
    }

    [Fact]
    public async Task The_chord_of_a_curve_is_not_where_it_runs()
    {
        var line = $"\"Location\":{{\"kind\":\"object\",\"typeName\":\"L\",\"members\":{{\"Curve\":{{\"kind\":\"object\",\"typeName\":\"{Db}HermiteSpline\",\"members\":{Line(Point(1, 1, 1), Point(25, 1, 1))}}}}}}}";
        var graph = await Open([Node(1, "Mechanical.Space", "A", "", Box(0, 0, 0, 10, 10, 10)), Node(2, "Mechanical.Duct", "Flex", line, Box(1, 0, 0, 25, 9, 2))], "");

        Spaces(graph, "Flex").Should().BeEmpty();
    }

    [Fact]
    public async Task What_is_drawn_in_a_view_or_is_larger_than_a_space_is_in_none()
    {
        var graph = await Model();

        Spaces(graph, "Tag").Should().BeEmpty();
        Spaces(graph, "Floor plate").Should().BeEmpty();
    }

    [Fact]
    public async Task An_object_without_a_level_gets_the_one_below_it()
    {
        var graph = await Model();

        var level = graph.Edges.Single(e => e.Kind == "level" && Name(graph, e.From) == "Lamp");
        (Name(graph, level.To), level.Computed).Should().Be(("Level 1", true));
    }

    [Fact]
    public async Task Classes_are_counted_with_the_relations_between_them()
    {
        var graph = await Model();

        var part = GraphQuery.OfClasses(graph, new GraphFilter { Relations = ["system", "space"] }, 100);

        part.Nodes.Single(n => n.Id == Db + "Mechanical.Space").Should().Match<GraphNode>(n => n.Count == 2 && n.Row == null);
        part.Edges.Select(e => (e.From[Db.Length..], e.To[Db.Length..], e.Count, e.Computed)).Should().Equal(
            ("FamilyInstance", "Mechanical.Space", 3, 2), ("Mechanical.Duct", "Mechanical.MechanicalSystem", 1, 0), ("Mechanical.Duct", "Mechanical.Space", 2, 2));
    }

    [Fact]
    public async Task What_the_limit_leaves_out_is_counted()
    {
        var graph = await Model();

        var part = GraphQuery.Near(graph, [Key(graph, "Office")], 1, 40, new GraphFilter { Relations = ["space"] }, 2)!;

        part.Nodes.Should().HaveCount(2);
        part.Total.Should().Be(4);
        part.Nodes.Single(n => n.Start).Should().Match<GraphNode>(n => n.Degree == 3 && n.Hidden == 2);
    }

    [Fact]
    public async Task An_object_with_many_relations_is_shown_and_not_followed_unless_it_is_the_start()
    {
        var graph = await Model();
        var filter = new GraphFilter { Relations = ["space"] };

        Names(GraphQuery.Near(graph, [Key(graph, "Lamp")], 2, 2, filter, 100)).Should().BeEquivalentTo("Lamp", "Office");
        Names(GraphQuery.Near(graph, [Key(graph, "Lamp")], 2, 3, filter, 100)).Should().BeEquivalentTo("Lamp", "Office", "Duct", "Recorded");
        Names(GraphQuery.Near(graph, [Key(graph, "Office")], 1, 1, filter, 100)).Should().BeEquivalentTo("Lamp", "Office", "Duct", "Recorded");
        GraphQuery.Near(graph, ["none"], 1, 40, filter, 100).Should().BeNull();
    }

    [Fact]
    public async Task Objects_are_narrowed_by_class_with_what_derives_from_it_words_and_stubs()
    {
        var graph = await Model();

        Names(GraphQuery.OfObjects(graph, new GraphFilter { Classes = [Db + "HostObject"] }, 100)).Should().BeEquivalentTo("Duct", "Floor plate");
        Names(GraphQuery.OfObjects(graph, new GraphFilter { Classes = [Db + "HostObject"], Without = [Db + "MEPCurve"] }, 100)).Should().Equal("Floor plate");
        Names(GraphQuery.OfObjects(graph, new GraphFilter { Text = "familyinstance LAMP" }, 100)).Should().Equal("Lamp");
        Names(GraphQuery.OfObjects(graph, new GraphFilter { Text = "Stub" }, 100)).Should().BeEmpty();
        Names(GraphQuery.OfObjects(graph, new GraphFilter { Text = "Stub", Stubs = true }, 100)).Should().Equal("Stub");
        GraphQuery.OfObjects(graph, new GraphFilter { Computed = false, Relations = ["space"] }, 100).Edges.Should().ContainSingle();

        // With what they are related to, which need not match, and is shown as far as there is room.
        var lamp = new GraphFilter { Text = "familyinstance LAMP", Relations = ["space"] };
        var with = GraphQuery.OfObjects(graph, lamp, 100, around: true);
        Names(with).First().Should().Be("Lamp");
        with.Nodes.Skip(1).Should().NotBeEmpty().And.OnlyContain(n => n.Class == Db + "Mechanical.Space");
        (with.Total, with.Edges.Count).Should().Be((1, with.Nodes.Count - 1));
        GraphQuery.OfObjects(graph, lamp, 1, around: true).Nodes.Should().ContainSingle();

        var one = GraphQuery.OfObjects(graph, new GraphFilter { Relations = ["space"] }, 1);
        (Names(one).Single(), one.Total).Should().Be(("Office", graph.Objects.Count - 1));
    }

    [Fact]
    public async Task The_page_can_ask_for_each_kind_of_graph()
    {
        await Model();
        using var workspace = new Workspace(Path.Combine(_folder, "work"));
        workspace.TryOpen(Path.Combine(_folder, "m.project.json"), workspace.NewWorkFolder());
        await workspace.Opened();
        var api = new ExplorerApi(workspace, typeof(GraphTests).Assembly);

        Read("/api/graph", "").GetProperty("nodes").EnumerateArray().Should().OnlyContain(n => n.GetProperty("count").GetInt32() > 0);
        Read("/api/graph", "relation=").GetProperty("edges").GetArrayLength().Should().Be(0);
        Read("/api/graph", "objects=1&class=" + Db + "Level").GetProperty("total").GetInt32().Should().Be(2);
        Read("/api/graph", "relation=space&key=" + Id(1)).GetProperty("nodes").GetArrayLength().Should().Be(4);
        api.Get("/api/graph", "key=none").Status.Should().Be(404);
        Read("/api/graph/relations", "").GetProperty("relations").EnumerateArray().Select(r => r.GetProperty("id").GetString()).Should().Contain("space");

        System.Text.Json.JsonElement Read(string path, string query) => System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(api.Get(path, query).Body);
    }

    private static string Name(ModelGraph graph, int at) => graph.Objects[at].Name!;

    private static string Key(ModelGraph graph, string name) => graph.Objects.Single(o => o.Name == name).Key;

    private static IEnumerable<string> Names(GraphPart? part) => part!.Nodes.Select(n => n.Row!.Name!);

    private static IEnumerable<(string, bool)> Spaces(ModelGraph graph, string name) =>
        graph.Edges.Where(e => e.Kind == "space" && Name(graph, e.From) == name).Select(e => (Name(graph, e.To), e.Computed)).OrderBy(e => e.Item1);

    private static readonly Dictionary<string, string> Bases = new()
    {
        ["Phase"] = "Element", ["Category"] = "Object", ["ElementType"] = "Element", ["HostObject"] = "Element", ["Wall"] = "HostObject", ["Floor"] = "HostObject", ["WallType"] = "ElementType", ["MEPCurve"] = "HostObject",
        ["Mechanical.Duct"] = "MEPCurve", ["FamilyInstance"] = "Element", ["SpatialElement"] = "Element", ["Mechanical.Space"] = "SpatialElement",
        ["MEPSystem"] = "Element", ["Mechanical.MechanicalSystem"] = "MEPSystem", ["Mechanical.MechanicalSystemType"] = "ElementType", ["Mechanical.Zone"] = "Element",
        ["DatumPlane"] = "Element", ["Level"] = "DatumPlane", ["Family"] = "Element", ["Dimension"] = "Element", ["SpatialElementTag"] = "Element",
        ["Architecture.RoomTag"] = "SpatialElementTag", ["View"] = "Element", ["ViewPlan"] = "View", ["IndependentTag"] = "Element"
    };

    private static string Id(int id) => $"a1b2c3d4-0000-4000-8000-0000000000ff-{id:x8}";

    private static string Ref(int id) => $$"""{"kind":"ref","ref":"{{Id(id)}}"}""";

    private static string Number(double value) => $$"""{"kind":"double","asDouble":{{value.ToString("R", CultureInfo.InvariantCulture)}}}""";

    private static string Point(double x, double y, double z) =>
        $$"""{"kind":"object","typeName":"{{Db}}XYZ","members":{"X":{{Number(x)}},"Y":{{Number(y)}},"Z":{{Number(z)}} } }""";

    private static string Line(string a, string b) => $$"""{"GetEndPoint":{"kind":"map","entries":{"0":{{a}},"1":{{b}} } } }""";

    private static string Box(double x0, double y0, double z0, double x1, double y1, double z1, string shapes = "") =>
        FormattableString.Invariant($$"""{"box":{"min":{"x":{{x0}},"y":{{y0}},"z":{{z0}} },"max":{"x":{{x1}},"y":{{y1}},"z":{{z1}} } },"shapes":[{{shapes}}]}""");

    private static string Node(int id, string type, string name, string members = "", string? geometry = null, string parameters = "") =>
        $$"""
        "{{Id(id)}}":{"class":"{{Db}}{{type}}","name":"{{name}}","members":{ {{members}} },"parameters":[{{parameters}}]{{(geometry is null ? "" : ",\"geometry\":" + geometry)}} }
        """;

    /// <summary>A solid with a flat floor and ceiling, 10 high, in coordinates of its own. The walls are of a type that is not tested.</summary>
    private static string Prism((double X, double Y)[] outline)
    {
        var edges = new List<string>();
        var faces = new List<string>();
        foreach (var z in new[] { 0, 10 })
        {
            var first = edges.Count;
            for (var i = 0; i < outline.Length; i++)
            {
                var (a, b) = (outline[i], outline[(i + 1) % outline.Length]);
                edges.Add($$"""{"id":{{edges.Count}},"curve":{"type":"{{Db}}Line","members":{{Line(Point(a.X, a.Y, z), Point(b.X, b.Y, z))}} } }""");
            }

            // One of the two runs against its edges.
            var loop = Enumerable.Range(first, outline.Length).Select(e => $$"""{"edgeId":{{e}},"reversed":{{(z == 0 ? "true" : "false")}}}""");
            faces.Add($$"""{"surface":{"type":"{{Db}}Plane","members":{"Normal":{{Point(0, 0, z == 0 ? -1 : 1)}},"Origin":{{Point(0, 0, z)}} } },"orientationMatchesSurface":true,"loops":[{"coEdges":[{{string.Join(',', z == 0 ? loop.Reverse() : loop)}}]}]}""");
        }

        faces.Add($$"""{"surface":{"type":"{{Db}}CylindricalSurface","members":{"Axis":{{Point(0, 0, 1)}} } },"orientationMatchesSurface":true,"loops":[]}""");
        return $$"""{"solids":[{"kind":"Solid","edges":[{{string.Join(',', edges)}}],"faces":[{{string.Join(',', faces)}}]}]}""";
    }

    private async Task<ModelGraph> Model()
    {
        var (office, store) = (new string('a', 64), new string('b', 64));
        // The store's shape is at the origin and turned a quarter, so that its placement matters.
        const string Turned = "\"placement\":{\"origin\":{\"x\":20,\"y\":10,\"z\":100},\"basisX\":{\"x\":0,\"y\":1,\"z\":0},\"basisY\":{\"x\":-1,\"y\":0,\"z\":0},\"basisZ\":{\"x\":0,\"y\":0,\"z\":1}}";
        const string Raised = "\"placement\":{\"origin\":{\"x\":0,\"y\":0,\"z\":100},\"basisX\":{\"x\":1,\"y\":0,\"z\":0},\"basisY\":{\"x\":0,\"y\":1,\"z\":0},\"basisZ\":{\"x\":0,\"y\":0,\"z\":1}}";
        string[] nodes =
        [
            Node(1, "Mechanical.Space", "Office", $"\"Level\":{Ref(3)}", Box(0, 0, 100, 20, 20, 110, $$"""{"shape":"{{office}}",{{Raised}}}""")),
            Node(2, "Mechanical.Space", "Store", $"\"Level\":{Ref(3)}", Box(10, 10, 100, 20, 20, 110, $$"""{"shape":"{{store}}",{{Turned}}}""")),
            Node(3, "Level", "Level 1", $"\"ProjectElevation\":{Number(100)}"),
            Node(4, "Level", "Level 2", $"\"ProjectElevation\":{Number(112)}"),
            Node(5, "Mechanical.MechanicalSystem", "Supply", $$"""
                "DuctNetwork":{"kind":"list","items":[{{Ref(6)}}]}
                """),
            Node(6, "Mechanical.Duct", "Duct", $$"""
                "MEPSystem":{{Ref(5)}},"Location":{"kind":"object","typeName":"{{Db}}LocationCurve","members":{"Curve":{"kind":"object","typeName":"{{Db}}Line","members":{{Line(Point(5, 15, 108), Point(18, 15, 108))}} } } }
                """, Box(5, 14, 107, 18, 16, 109)),
            Node(7, "FamilyInstance", "Lamp", $"\"Host\":{Ref(6)}", Box(4, 4, 108, 5, 5, 109), $$"""{"kind":"builtIn","key":"HOST_ID_PARAM","storageType":"ElementId","value":{{Ref(6)}} }"""),
            Node(8, "FamilyInstance", "Shelf", "", Box(14, 14, 100, 15, 15, 104)),
            Node(9, "FamilyInstance", "Recorded", $"\"Space\":{Ref(1)}", Box(16, 16, 100, 17, 17, 104)),
            Node(10, "FamilyInstance", "Outside", "", Box(30, 5, 100, 31, 6, 104)),
            Node(11, "IndependentTag", "Tag", $"\"OwnerViewId\":{Ref(12)}", Box(5, 5, 105, 6, 6, 105)),
            Node(12, "ViewPlan", "Plan"),
            Node(13, "Floor", "Floor plate", $"\"LevelId\":{Ref(3)}", Box(-5, -5, 101, 25, 15, 102)),
            $$"""
            "{{Id(14)}}":{"class":"{{Db}}FamilyInstance","name":"Stub","stub":true}
            """
        ];
        return await Open(nodes, $$"""
            "{{office}}":{{Prism([(0, 0), (20, 0), (20, 10), (10, 10), (10, 20), (0, 20)])}},"{{store}}":{{Prism([(0, 0), (10, 0), (10, 10), (0, 10)])}}
            """);
    }

    private async Task<ModelGraph> Open(string[] nodes, string shapes)
    {
        var types = string.Join(',', Bases.Select(b => $$"""
            "{{Db}}{{b.Key}}":{"base":"{{Db}}{{b.Value}}"}
            """));
        var path = Path.Combine(_folder, "m.project.json");
        await File.WriteAllTextAsync(path, $$"""
            {"kind":"project","schemaVersion":1,"types":{"{{Db}}Element":{},{{types}} },"nodes":{ {{string.Join(',', nodes)}} },
             "geometry":{ {{shapes}} } }
            """);
        _capture = OpenCapture.Open(path, new WorkFolder(Path.Combine(_folder, "own")));
        return _capture.Graph();
    }
}
