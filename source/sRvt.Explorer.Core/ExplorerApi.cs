using System.Collections.Specialized;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Web;
using sRvt.Index;
using sRvt.Serialization;

namespace sRvt.Explorer;

/// <param name="Status">An HTTP status, 200 or 404.</param>
/// <param name="ContentType">Null when there is no body.</param>
internal sealed record ApiAnswer(int Status, string? ContentType, byte[] Body)
{
    public static ApiAnswer NotFound { get; } = new(404, null, []);
}

/// <summary>
/// The page and all that it reads, by address, however the address came: a window answers its page from here without a
/// server, and the development server passes requests on. Safe for use by several requests at once.
/// </summary>
/// <param name="pages">Has the files of the page as resources named <c>web/...</c>.</param>
/// <param name="settings">The folder of the settings; null for that of the user.</param>
internal sealed class ExplorerApi(Workspace workspace, Assembly pages, string? settings = null)
{
    private const int MostRows = 500;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly Dictionary<string, string> ContentTypes = new()
    {
        [".html"] = "text/html; charset=utf-8", [".js"] = "text/javascript; charset=utf-8", [".css"] = "text/css; charset=utf-8"
    };

    /// <summary>What every answer must be sent with. The page gets nothing from anywhere else and sends nothing out.</summary>
    public static IReadOnlyDictionary<string, string> Headers { get; } = new Dictionary<string, string>
    {
        ["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'",
        ["X-Content-Type-Options"] = "nosniff",
        ["Referrer-Policy"] = "no-referrer",
        ["Cross-Origin-Resource-Policy"] = "same-origin",
        ["Cache-Control"] = "no-store"
    };

    /// <summary>Answer a read.</summary>
    /// <param name="path">Such as <c>/api/object</c>.</param>
    /// <param name="queryString">With or without its question mark, still escaped.</param>
    public ApiAnswer Get(string path, string queryString)
    {
        var query = HttpUtility.ParseQueryString(queryString);
        return path switch
        {
            "/" => Page("index.html"),
            _ when path.StartsWith("/web/", StringComparison.Ordinal) => Page(path["/web/".Length..]),
            "/api/status" => Send(workspace.Status),
            "/api/settings" => Send(ExplorerSettings.Load(settings)),
            "/api/capture" => Send(workspace.With(Overview)),
            "/api/objects" => Send(workspace.With(capture => Objects(capture, query))),
            "/api/search" => Send(workspace.With(capture => Search(capture, query))),
            "/api/object" => Send(workspace.With(capture => Object(capture, query["key"] ?? ""))),
            "/api/usedby" => Send(workspace.With(capture => UsedBy(capture, query["key"] ?? "", Number(query, "limit", 100, 1, 100_000)))),
            "/api/preview" => Send(workspace.With(capture => query["hash"] is { } hash ? capture.ShapePreview(hash) : capture.ObjectPreview(query["key"] ?? ""))),
            "/api/graph" => Send(workspace.With(capture => Graph(capture, query))),
            "/api/graph/relations" => Send(workspace.With(capture => new { capture.Graph().Relations, capture.Graph().Containment })),
            // As canonical JSON writes them, so that what is copied or saved here is what any other sRvt tool gives.
            "/api/json/object" => SendText(workspace.With(capture => capture.ObjectJson(query["key"] ?? ""))),
            "/api/json/shape" => SendText(workspace.With(capture => capture.ShapeJson(query["hash"] ?? ""))),
            _ => ApiAnswer.NotFound
        };
    }

    /// <summary>Do what changes something. The caller makes sure that our own page asks.</summary>
    public ApiAnswer Post(string path, string queryString)
    {
        // The page can only name one of these, and not a path.
        string? file = path != "/api/settings/open" ? null : HttpUtility.ParseQueryString(queryString)["file"] switch
        {
            "settings" => ExplorerSettings.SettingsFile,
            "keybindings" => ExplorerSettings.KeybindingsFile,
            _ => null
        };
        if (file is null)
            return ApiAnswer.NotFound;
        var made = SettingsEditor.Prepare(settings ?? ExplorerSettings.DefaultFolder, file);
        return Send(new { path = made, shown = SettingsEditor.Show(made) });
    }

    private static object Overview(OpenCapture capture)
    {
        var envelope = capture.Envelope;
        return new
        {
            capture.Path, capture.Size, capture.IndexPath, capture.Count, capture.Classes, capture.Categories, capture.Hierarchy,
            Document = envelope.Source, envelope.RevitVersion, envelope.CapturedUtc, envelope.Scope, envelope.Warnings,
            Coverage = envelope.Coverage is { } coverage
                ? new
                {
                    Classes = coverage.Classes.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => new
                    {
                        Name = c.Key, c.Value.Present, c.Value.Captured, c.Value.GeometryOnly, c.Value.Stub, OutOfScope = c.Value.OutOfScope()
                    }),
                    coverage.NotCaptured
                }
                : null
        };
    }

    private static object Objects(OpenCapture capture, NameValueCollection query)
    {
        var filter = new ObjectFilter
        {
            Class = query["class"],
            Category = query["category"],
            Text = query["q"],
            Stubs = query["stubs"] != "0",
            Values = (query.GetValues("value") ?? []).Take(CaptureIndex.MaxValueTests).Select(Test).ToList()
        };
        var (rows, total) = capture.Find(filter, Number(query, "offset", 0, 0, int.MaxValue), Number(query, "limit", 200, 1, MostRows));
        return new { rows, total };
    }

    private static object Search(OpenCapture capture, NameValueCollection query) =>
        capture.Search(query["q"] ?? "", query["stubs"] != "0", Number(query, "limit", 300, 1, MostRows));

    /// <summary>The classes, or with <c>key</c> what is near some objects, or with <c>objects=1</c> all objects that match, and with <c>around=1</c> what these are related to.</summary>
    private static object? Graph(OpenCapture capture, NameValueCollection query)
    {
        var filter = new GraphFilter
        {
            Classes = Texts("class") ?? [], Without = Texts("without") ?? [], Categories = Texts("category") ?? [], Text = query["q"] ?? "",
            Relations = Texts("relation"), Computed = query["computed"] != "0", Stubs = query["stubs"] == "1"
        };
        var limit = Number(query, "limit", 300, 1, 2000);
        return Texts("key") is { } keys
            ? GraphQuery.Near(capture.Graph(), keys, Number(query, "steps", 1, 1, 6), Number(query, "hub", 40, 1, int.MaxValue), filter, limit)
            : query["objects"] == "1" ? GraphQuery.OfObjects(capture.Graph(), filter, limit, query["around"] == "1") : GraphQuery.OfClasses(capture.Graph(), filter, limit);

        string[]? Texts(string name) => query.GetValues(name);
    }

    /// <summary>A condition as the page sends it: a JSON array of <c>parameter</c> or <c>member</c>, its name, and the text or number it equals.</summary>
    private static ValueTest Test(string json)
    {
        var parts = JsonSerializer.Deserialize<string[]>(json);
        if (parts is not [("parameter" or "member") and var place, { } name, { } value])
            throw new JsonException("A value condition is [\"parameter\" or \"member\", name, value].");
        var test = place == "parameter" ? ValueTest.Parameter(name) : ValueTest.Member(name);
        test.EqualTo = value;
        return test;
    }

    private static object? Object(OpenCapture capture, string key)
    {
        if (capture.Row(key) is not { } row || capture.Node(key) is not { } node)
            return null;

        var type = capture.TypeOf(key, node);
        var typeParameters = type is null ? [] : capture.Node(type.Key)?.Parameters ?? [];
        return new
        {
            row, node = Canonical(node), uses = capture.Uses(key), declared = capture.Declared(node), preview = capture.HasPreview(node),
            parameterNames = capture.SharedNames((node.Parameters ?? []).Concat(typeParameters)),
            type = type is null ? null : new { row = type, parameters = Canonical(typeParameters) },
            workset = capture.WorksetOf(node)
        };
    }

    /// <summary>A part of a capture as the file has it, to go inside an answer.</summary>
    private static JsonElement Canonical<T>(T value) => JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(value));

    private static object UsedBy(OpenCapture capture, string key, int limit)
    {
        var page = capture.UsedBy(key, limit);
        return new { items = page.Items.Select(r => new { row = ObjectRow.Of(r.Source), r.Path }), more = page.HasMore };
    }

    private ApiAnswer Page(string name)
    {
        if (!ContentTypes.TryGetValue(Path.GetExtension(name), out var type))
            return ApiAnswer.NotFound;
        using var stream = pages.GetManifestResourceStream("web/" + name);
        if (stream is null)
            return ApiAnswer.NotFound;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return new ApiAnswer(200, type, copy.ToArray());
    }

    private static ApiAnswer Send(object? value) => value is null ? ApiAnswer.NotFound : SendText(JsonSerializer.Serialize(value, Json));

    private static ApiAnswer SendText(string? json) =>
        json is null ? ApiAnswer.NotFound : new ApiAnswer(200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));

    private static int Number(NameValueCollection query, string name, int otherwise, int least, int most) =>
        int.TryParse(query[name], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? Math.Clamp(number, least, most) : otherwise;
}
