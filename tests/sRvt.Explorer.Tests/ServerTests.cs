using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;

namespace sRvt.Explorer.Tests;

/// <summary>The explorer as a browser sees it: a real server on a free port, over the captures in the repository.</summary>
public sealed class ServerTests : IAsyncLifetime
{
    private const string Wall = "60f91daf-3dd7-4283-a86d-24137b73f3da-0001fd0c";
    private const string WallType = "60f91daf-3dd7-4283-a86d-24137b73f3da-0001fd0b";
    private const string Shape = "b11bf937c42e5edef44df3280d8ba80f3196d203db86b1dea4cbdebd52ef6e98";

    private readonly string _folder = Directory.CreateTempSubdirectory("srvt-explorer-tests").FullName;
    private readonly HttpClient _http = new();
    private Workspace _workspace = null!;
    private WebApplication _app = null!;

    private string Work => Path.Combine(_folder, "work");

    public async Task InitializeAsync()
    {
        _workspace = new Workspace(Work);
        (_app, _http.BaseAddress) = await ExplorerServer.Start(_workspace, 0);
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
        _workspace.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("v1-geometry.capture.json", false)]
    [InlineData("v2-geometry.capture.json", false)]
    [InlineData("v2-geometry.capture.json", true)]
    public async Task A_capture_of_either_version_zipped_or_not_is_listed(string fixture, bool zipped)
    {
        await Open(fixture, zipped);

        var all = await Get("/api/objects");
        all.GetProperty("total").GetInt32().Should().Be(3);
        var overview = await Get("/api/capture");
        overview.GetProperty("classes").EnumerateArray().Select(c => c.GetProperty("name").GetString())
            .Should().Equal("Autodesk.Revit.DB.Level", "Autodesk.Revit.DB.Wall", "Autodesk.Revit.DB.WallType");
        overview.GetProperty("warnings").GetArrayLength().Should().Be(1);
    }

    /// <summary>As the page sends it: the objects, an object and a shape are those of the plain file.</summary>
    [Fact]
    public async Task A_package_shows_what_the_plain_file_does()
    {
        await Open("v2-geometry.capture.json");
        string[] pages = ["/api/objects", "/api/capture", "/api/json/object?key=" + Wall, "/api/json/shape?hash=" + Shape];
        var plain = new List<string>();
        foreach (var page in pages) plain.Add(await _http.GetStringAsync(page));

        var path = Path.Combine(_folder, "p.project.zip");
        DocumentCaptureFile.SaveFile(Fixture("v2-geometry.capture.json"), path);
        await Upload("p.project.zip", await File.ReadAllBytesAsync(path));

        _workspace.Status.Should().Be(new WorkspaceStatus("open", "p.project.zip"));
        for (var i = 0; i < pages.Length; i++)
        {
            var packaged = await _http.GetStringAsync(pages[i]);
            if (pages[i] == "/api/capture") JsonSerializer.Deserialize<JsonElement>(packaged).GetProperty("classes").GetRawText()
                .Should().Be(JsonSerializer.Deserialize<JsonElement>(plain[i]).GetProperty("classes").GetRawText());
            else packaged.Should().Be(plain[i]);
        }
    }

    [Theory]
    [InlineData("class=Autodesk.Revit.DB.Wall", Wall)]
    [InlineData("q=basic%20WALL", Wall)]
    [InlineData("q=0001fd0b", WallType)]
    [InlineData("category=OST_Walls&q=200mm", WallType)]
    [InlineData("value=%5B%22member%22,%22Flipped%22,%22true%22%5D", Wall)]
    [InlineData("value=%5B%22member%22,%22Overrides%5B%27Category%27%5D%22,%22BuiltInCategory.OST_Walls%22%5D", Wall)]
    [InlineData("value=%5B%22member%22,%22Flipped%22,%22false%22%5D")]
    [InlineData("q=nothing%20like%20this")]
    public async Task Objects_are_found_by(string query, params string[] keys)
    {
        await Open("v2-geometry.capture.json");

        Keys(await Get("/api/objects?" + query)).Should().Equal(keys);
    }

    [Fact]
    public async Task Stubs_can_be_left_out_and_pages_go_on_where_the_last_one_ended()
    {
        await Open("v2-geometry.capture.json");

        Keys(await Get("/api/objects?stubs=0")).Should().BeEquivalentTo(Wall, WallType);
        var all = Keys(await Get("/api/objects"));
        var second = await Get("/api/objects?offset=1&limit=1");
        Keys(second).Should().Equal(all[1]);
        second.GetProperty("total").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task An_object_comes_with_its_values_and_the_references_both_ways()
    {
        await Open("v2-geometry.capture.json");

        var wall = await Get("/api/object?key=" + Wall);
        wall.GetProperty("node").GetProperty("members").GetProperty("Width").GetProperty("asDouble").GetDouble().Should().Be(0.1);
        wall.GetProperty("node").GetProperty("geometry").GetProperty("shapes")[0].GetProperty("shape").GetString().Should().Be(Shape);
        wall.GetProperty("uses").EnumerateArray().Select(u => u.GetProperty("key").GetString()).Should().Contain(WallType);

        var users = await Get("/api/usedby?key=" + WallType);
        users.GetProperty("items").EnumerateArray().Should().Contain(i =>
            i.GetProperty("row").GetProperty("key").GetString() == Wall && i.GetProperty("path").GetString() == "WallType");
        (await Get("/api/usedby?key=BuiltInCategory.OST_Walls")).GetProperty("items").GetArrayLength().Should().BePositive();
    }

    [Fact]
    public async Task An_element_id_is_the_end_of_a_unique_id_and_null_for_any_other_key()
    {
        await OpenText(Model);

        var ids = (await Get("/api/objects")).GetProperty("rows").EnumerateArray()
            .ToDictionary(r => r.GetProperty("key").GetString()!, r => r.GetProperty("elementId"));
        ids[Id(0x64)].GetInt64().Should().Be(100);
        ids[Id(0xfffffffe)].GetInt64().Should().Be(4294967294);
        ids["BuiltInCategory.OST_Walls"].ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task The_hierarchy_has_every_class_with_objects_and_what_it_derives_from()
    {
        await OpenText(Model);

        Hierarchy(await Get("/api/capture")).Should().Equal(
            ("Autodesk.Revit.DB.Element", null, 0, 0),
            ("Autodesk.Revit.DB.ElementType", "Autodesk.Revit.DB.Element", 0, 0),
            ("Autodesk.Revit.DB.HostObject", "Autodesk.Revit.DB.Element", 0, 0),
            ("Autodesk.Revit.DB.Level", "Not.In.Types", 1, 1),
            ("Autodesk.Revit.DB.SharedParameterElement", "Autodesk.Revit.DB.Element", 2, 0),
            ("Autodesk.Revit.DB.Wall", "Autodesk.Revit.DB.HostObject", 3, 0),
            ("Autodesk.Revit.DB.WallType", "Autodesk.Revit.DB.ElementType", 1, 0),
            ("Not.In.Types", null, 0, 0),
            ("", null, 1, 1));
    }

    [Fact]
    public async Task Without_types_the_hierarchy_is_flat()
    {
        await Open("v1-geometry.capture.json");

        Hierarchy(await Get("/api/capture")).Should().Equal(
            ("Autodesk.Revit.DB.Level", null, 1, 1), ("Autodesk.Revit.DB.Wall", null, 1, 0), ("Autodesk.Revit.DB.WallType", null, 1, 0));
    }

    [Fact]
    public async Task A_search_gives_classes_by_their_best_row_and_counts_what_it_leaves_out()
    {
        await OpenText(Model);

        var all = await Get("/api/search?q=wall");
        all.GetProperty("total").GetInt32().Should().Be(5);
        Groups(all).Should().Equal(("Autodesk.Revit.DB.Wall", 3, 3), ("", 1, 1), ("Autodesk.Revit.DB.WallType", 1, 1));

        var cut = await Get("/api/search?q=wall&limit=1");
        cut.GetProperty("total").GetInt32().Should().Be(5);
        Groups(cut).Should().Equal(("Autodesk.Revit.DB.Wall", 3, 1), ("", 1, 0), ("Autodesk.Revit.DB.WallType", 1, 0));

        Groups(await Get("/api/search?q=wall&stubs=0")).Should().Equal(("Autodesk.Revit.DB.Wall", 3, 3), ("Autodesk.Revit.DB.WallType", 1, 1));
        Groups(await Get("/api/search?q=100")).First().Should().Be(("Autodesk.Revit.DB.Wall", 1, 1));
        (await Get("/api/search?q=nothing%20like%20this")).GetProperty("total").GetInt32().Should().Be(0);
    }

    [Theory]
    [InlineData(0x64, "by its parameter")]
    [InlineData(0x65, "by its member")]
    public async Task An_object_comes_with_its_type_and_the_names_of_the_shared_parameters_of_both(uint id, string because)
    {
        await OpenText(Model);

        var wall = await Get("/api/object?key=" + Id(id));

        var type = wall.GetProperty("type");
        type.GetProperty("row").GetProperty("name").GetString().Should().Be("Generic", because);
        type.GetProperty("parameters")[0].GetProperty("key").GetString().Should().Be(OnType);
        type.GetProperty("parameters")[0].GetProperty("value").GetProperty("asString").GetString().Should().Be("EI 60");
        // The third shared parameter has no definition in the capture.
        wall.GetProperty("parameterNames").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString())
            .Should().Equal(id == 0x64
                ? new Dictionary<string, string?> { [OnWall] = "Asset Tag", [OnType] = "Fire Class" }
                : new Dictionary<string, string?> { [OnType] = "Fire Class" });
    }

    [Fact]
    public async Task An_object_that_says_null_for_its_members_and_parameters_can_be_read()
    {
        await OpenText($$"""
            {"kind":"project","schemaVersion":1,"nodes":{"{{Id(1)}}":{"class":"A","name":"a","members":null,"parameters":null},
             "{{Id(2)}}":{"class":"A","name":"b","parameters":null} } }
            """);

        foreach (var id in new uint[] { 1, 2 })
            (await Get("/api/object?key=" + Id(id))).GetProperty("row").GetProperty("class").GetString().Should().Be("A");
    }

    [Fact]
    public async Task An_object_comes_with_the_classes_that_declare_its_members_and_those_of_the_objects_in_it()
    {
        const string Curve = """{"kind":"object","typeName":"Line","members":{"Length":{"kind":"int","asInteger":1}}}""";
        await OpenText($$$"""
            {"kind":"project","schemaVersion":1,"types":{"Element":{},"A":{"base":"Element"},"B":{"base":"Element"},"Curve":{},"Line":{"base":"Curve"}},"nodes":{
             "{{{Id(1)}}}":{"class":"A","name":"a","members":{"Id":{"kind":"null"},"OnlyA":{"kind":"list","items":[ {{{Curve}}} ]}},"parameters":[]},
             "{{{Id(2)}}}":{"class":"B","name":"b","members":{"Id":{"kind":"null"},"OnlyB":{"kind":"null"} },"parameters":[]}} }
            """);

        var declared = (await Get("/api/object?key=" + Id(1))).GetProperty("declared");

        Of("A").Should().Equal("Element: Id", "A: OnlyA");
        Of("Line").Should().Equal("Curve|Line: Length");

        IEnumerable<string> Of(string type) => declared.GetProperty(type).GetProperty("groups").EnumerateArray().Select(g =>
            string.Join('|', g.GetProperty("classes").EnumerateArray()) + ": " + string.Join(',', g.GetProperty("members").EnumerateArray()));
    }

    [Fact]
    public async Task What_the_capture_says_it_does_not_hold_is_listed_with_the_class_that_declares_it()
    {
        await OpenText($$$"""
            {"kind":"project","schemaVersion":1,"types":{"Autodesk.Revit.DB.Element":{},"N.Wall":{"base":"Autodesk.Revit.DB.Element"}},
             "coverage":{"classes":{},"notCaptured":[
              {"area":"computed","reason":"Revit computes it.","members":["Autodesk.Revit.DB.Element.GetMaterialIds","Autodesk.Revit.DB.Element.Id","N.Wall.GetX","N.Door.GetY"]},
              {"area":"families","reason":"Not about members."} ]},"nodes":{
             "{{{Id(1)}}}":{"class":"N.Wall","name":"a","members":{"Id":{"kind":"null"},"Width":{"kind":"null"} },"parameters":[]},
             "{{{Id(2)}}}":{"class":"N.Wall","name":"b","stub":true,"members":{},"parameters":[]} } }
            """);

        var wall = (await Get("/api/object?key=" + Id(1))).GetProperty("declared").GetProperty("N.Wall");

        wall.GetProperty("absent").EnumerateArray().Select(m => $"{m.GetProperty("name")}: {m.GetProperty("area")}")
            .Should().BeEquivalentTo("GetX: computed", "GetMaterialIds: computed", "BoundingBox: recorded only with shapes");
        var groups = wall.GetProperty("groups").EnumerateArray().ToDictionary(
            g => string.Join('|', g.GetProperty("classes").EnumerateArray()), g => string.Join(',', g.GetProperty("members").EnumerateArray()));
        groups["Autodesk.Revit.DB.Element"].Should().Be("BoundingBox,GetMaterialIds");
        groups["N.Wall"].Should().Be("GetX");
        (await Get("/api/object?key=" + Id(2))).GetProperty("declared").EnumerateObject().Should().BeEmpty();
    }

    [Fact]
    public async Task An_object_comes_with_its_workset_when_the_capture_has_it()
    {
        const string InWorkset = "\"WorksetId\":{\"kind\":\"object\",\"typeName\":\"Autodesk.Revit.DB.WorksetId\",\"members\":{\"IntegerValue\":{\"kind\":\"int\",\"asInteger\":";
        await OpenText($$$"""
            {"kind":"project","schemaVersion":1,"nodes":{
             "Workset:4f1a2b3c-0000-4000-8000-000000000001":{"class":"Autodesk.Revit.DB.Workset","name":"Shell","parameters":[],"members":{
              "Id":{"kind":"object","typeName":"Autodesk.Revit.DB.WorksetId","members":{"IntegerValue":{"kind":"int","asInteger":3} } } } },
             "{{{Id(1)}}}":{"class":"N.Wall","name":"a","parameters":[],"members":{ {{{InWorkset}}}3} } } } },
             "{{{Id(2)}}}":{"class":"N.Wall","name":"b","parameters":[],"members":{ {{{InWorkset}}}4} } } } },
             "{{{Id(3)}}}":{"class":"N.Wall","name":"c","parameters":[],"members":{}} } }
            """);

        (await Get("/api/object?key=" + Id(1))).GetProperty("workset").GetProperty("name").GetString().Should().Be("Shell");
        (await Get("/api/object?key=" + Id(2))).TryGetProperty("workset", out _).Should().BeFalse("Revit made that one itself");
        (await Get("/api/object?key=" + Id(3))).TryGetProperty("workset", out _).Should().BeFalse();
    }

    [Fact]
    public async Task An_object_without_a_type_in_the_capture_has_none()
    {
        await OpenText(Model);

        var wall = await Get("/api/object?key=" + Id(0xfffffffe));

        wall.TryGetProperty("type", out _).Should().BeFalse();
        wall.GetProperty("parameterNames").EnumerateObject().Should().BeEmpty();
    }

    [Fact]
    public async Task What_can_be_drawn_says_so_and_comes_as_numbers()
    {
        await Open("v2-geometry.capture.json");

        (await Get("/api/object?key=" + Wall)).GetProperty("preview").GetBoolean().Should().BeTrue();
        (await Get("/api/object?key=" + WallType)).GetProperty("preview").GetBoolean().Should().BeFalse();
        foreach (var address in new[] { "/api/preview?key=" + Wall, "/api/preview?hash=" + Shape })
        {
            var preview = await Get(address);
            preview.GetProperty("triangles").GetArrayLength().Should().BePositive();
            preview.GetProperty("shapes")[0].GetProperty("hash").GetString().Should().Be(Shape);
            preview.GetProperty("parts")[0].GetProperty("path")[0].GetString().Should().Be("solids");
            preview.GetProperty("normals").GetArrayLength().Should().Be(preview.GetProperty("points").GetArrayLength());
        }

        (await _http.GetAsync("/api/preview?key=" + WallType)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _http.GetAsync("/api/preview?hash=none")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_shape_is_given_in_its_serialized_form()
    {
        await Open("v2-geometry.capture.json");

        var shape = await _http.GetStringAsync("/api/json/shape?hash=" + Shape);
        var expected = DocumentCaptureFile.Read(Fixture("v2-geometry.capture.json")).Geometry[Shape];
        shape.Should().Be(Serialization.CanonicalJson.Serialize(expected));
    }

    [Theory]
    [InlineData("/api/object?key=none")]
    [InlineData("/api/json/object?key=none")]
    [InlineData("/api/json/shape?hash=none")]
    [InlineData("/web/none.js")]
    public async Task What_is_not_there_is_not_found(string path)
    {
        await Open("v2-geometry.capture.json");

        (await _http.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_file_that_is_no_project_capture_is_refused_with_a_reason_and_leaves_nothing()
    {
        await Upload("model.project.json", "{}"u8.ToArray());
        var status = await Get("/api/status");
        status.GetProperty("state").GetString().Should().Be("failed");
        status.GetProperty("error").GetString().Should().NotBeNullOrWhiteSpace().And.NotStartWith("Unexpected");

        await Upload("duct.family.json", "{}"u8.ToArray());
        (await Get("/api/status")).GetProperty("error").GetString().Should().Contain("family capture");
        Directory.GetDirectories(Work).Should().BeEmpty();
    }

    [Fact]
    public async Task An_uploaded_copy_and_its_index_go_away_when_another_capture_is_opened()
    {
        await Upload("../first.project.json", await File.ReadAllBytesAsync(Fixture("v2-geometry.capture.json")));
        (await Get("/api/status")).GetProperty("name").GetString().Should().Be("first.project.json");
        var first = Directory.GetDirectories(Work).Should().ContainSingle().Subject;

        await Upload("second.project.json", await File.ReadAllBytesAsync(Fixture("v2-geometry.capture.json")));

        Directory.Exists(first).Should().BeFalse();
        Directory.GetDirectories(Work).Should().ContainSingle();
    }

    [Fact]
    public async Task Other_sites_cannot_reach_a_capture()
    {
        using var renamed = new HttpRequestMessage(HttpMethod.Get, "/api/status") { Headers = { Host = $"evil.test:{_http.BaseAddress!.Port}" } };
        (await _http.SendAsync(renamed)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var foreign = new HttpRequestMessage(HttpMethod.Post, "/api/open?name=x.json") { Content = new StringContent("{}") };
        foreign.Headers.Add("Origin", "http://evil.test");
        (await _http.SendAsync(foreign)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var unnamed = new HttpRequestMessage(HttpMethod.Post, "/api/open?name=x.json") { Content = new StringContent("{}") };
        (await _http.SendAsync(unnamed)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await _http.GetAsync("/")).Headers.GetValues("Content-Security-Policy").Single().Should().Contain("default-src 'none'");
    }

    [Fact]
    public void Folders_of_a_killed_process_are_deleted_and_those_in_use_are_kept()
    {
        var root = Path.Combine(_folder, "other");
        var left = Directory.CreateDirectory(Path.Combine(root, "left")).FullName;
        File.WriteAllText(Path.Combine(left, "in-use"), "");
        using var used = new WorkFolder(root);

        WorkFolder.DeleteLeftovers(root);

        Directory.GetDirectories(root).Should().Equal(used.Path);
    }

    private const string OnWall = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string OnType = "3f2504e0-4f89-11d3-9a0c-0305e82c3302";

    /// <summary>Three walls, one of them without a type, with bases that end in a type the table does not have.</summary>
    private static readonly string Model = $$"""
        {
          "kind": "project", "schemaVersion": 1, "source": "Model", "revitVersion": "2024", "capturedUtc": "2026-01-01T00:00:00Z",
          "types": {
            "Autodesk.Revit.DB.Element": {},
            "Autodesk.Revit.DB.ElementType": { "base": "Autodesk.Revit.DB.Element" },
            "Autodesk.Revit.DB.HostObject": { "base": "Autodesk.Revit.DB.Element" },
            "Autodesk.Revit.DB.Level": { "base": "Not.In.Types" },
            "Autodesk.Revit.DB.SharedParameterElement": { "base": "Autodesk.Revit.DB.Element" },
            "Autodesk.Revit.DB.Wall": { "base": "Autodesk.Revit.DB.HostObject" },
            "Autodesk.Revit.DB.WallType": { "base": "Autodesk.Revit.DB.ElementType" }
          },
          "nodes": {
            "BuiltInCategory.OST_Walls": { "name": "Walls", "stub": true },
            "{{Id(0x10)}}": { "class": "Autodesk.Revit.DB.SharedParameterElement", "name": "Asset Tag",
              "members": { "GuidValue": { "kind": "string", "asString": "{{OnWall}}" } } },
            "{{Id(0x11)}}": { "class": "Autodesk.Revit.DB.SharedParameterElement", "name": "Fire Class",
              "members": { "GuidValue": { "kind": "string", "asString": "{{OnType}}" } } },
            "{{Id(0x20)}}": { "class": "Autodesk.Revit.DB.Level", "name": "Level 1", "stub": true },
            "{{Id(0x30)}}": { "class": "Autodesk.Revit.DB.WallType", "name": "Generic",
              "parameters": [ { "kind": "shared", "key": "{{OnType}}", "storageType": "String", "value": { "kind": "string", "asString": "EI 60" } } ] },
            "{{Id(0x64)}}": { "class": "Autodesk.Revit.DB.Wall", "category": "OST_Walls", "name": "Wall A",
              "parameters": [
                { "kind": "builtIn", "key": "ELEM_TYPE_PARAM", "storageType": "ElementId", "value": { "kind": "ref", "ref": "{{Id(0x30)}}" } },
                { "kind": "shared", "key": "{{OnWall}}", "storageType": "String", "value": { "kind": "string", "asString": "A-1" } },
                { "kind": "shared", "key": "3f2504e0-4f89-11d3-9a0c-0305e82c3303", "storageType": "String", "value": { "kind": "null" } }
              ] },
            "{{Id(0x65)}}": { "class": "Autodesk.Revit.DB.Wall", "category": "OST_Walls", "name": "Wall B",
              "members": { "GetTypeId": { "kind": "ref", "ref": "{{Id(0x30)}}" } } },
            "{{Id(0xfffffffe)}}": { "class": "Autodesk.Revit.DB.Wall", "category": "OST_Walls", "name": "Wall C",
              "members": { "GetTypeId": { "kind": "null" } } }
          }
        }
        """;

    private static string Id(uint id) => $"a1b2c3d4-0000-4000-8000-0000000000ff-{id:x8}";

    private static (string?, string?, int, int)[] Hierarchy(JsonElement overview) =>
        overview.GetProperty("hierarchy").EnumerateArray().Select(c => (c.GetProperty("name").GetString(), c.GetProperty("base").GetString(),
            c.GetProperty("count").GetInt32(), c.GetProperty("stubs").GetInt32())).ToArray();

    private static (string?, int, int)[] Groups(JsonElement result) =>
        result.GetProperty("groups").EnumerateArray().Select(g => (g.GetProperty("class").GetString(),
            g.GetProperty("total").GetInt32(), g.GetProperty("rows").GetArrayLength())).ToArray();

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "ProjectCapture", "Versions", name);

    private static string?[] Keys(JsonElement page) =>
        page.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("key").GetString()).ToArray();

    private async Task Open(string fixture, bool zipped = false)
    {
        var path = Path.Combine(_folder, "model.project.json" + (zipped ? ".gz" : ""));
        await using (var from = File.OpenRead(Fixture(fixture)))
        await using (Stream to = zipped ? new GZipStream(File.Create(path), CompressionLevel.Fastest) : File.Create(path))
            await from.CopyToAsync(to);

        _workspace.TryOpen(path, _workspace.NewWorkFolder()).Should().BeTrue();
        await _workspace.Opened();
        _workspace.Status.Should().Be(new WorkspaceStatus("open", Path.GetFileName(path)));
    }

    private async Task OpenText(string json)
    {
        var path = Path.Combine(_folder, "text.project.json");
        await File.WriteAllTextAsync(path, json);
        _workspace.TryOpen(path, _workspace.NewWorkFolder()).Should().BeTrue();
        await _workspace.Opened();
        _workspace.Status.Should().Be(new WorkspaceStatus("open", Path.GetFileName(path)));
    }

    private async Task Upload(string name, byte[] content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/open?name=" + Uri.EscapeDataString(name)) { Content = new ByteArrayContent(content) };
        request.Headers.Add("Origin", _http.BaseAddress!.GetLeftPart(UriPartial.Authority));
        (await _http.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.OK);
        await _workspace.Opened();
    }

    private async Task<JsonElement> Get(string path) => JsonSerializer.Deserialize<JsonElement>(await _http.GetStringAsync(path));
}
