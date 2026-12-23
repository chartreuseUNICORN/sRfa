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

    private async Task Upload(string name, byte[] content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/open?name=" + Uri.EscapeDataString(name)) { Content = new ByteArrayContent(content) };
        request.Headers.Add("Origin", _http.BaseAddress!.GetLeftPart(UriPartial.Authority));
        (await _http.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.OK);
        await _workspace.Opened();
    }

    private async Task<JsonElement> Get(string path) => JsonSerializer.Deserialize<JsonElement>(await _http.GetStringAsync(path));
}
