using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using sRvt.Index;
using sRvt.Serialization;

namespace sRvt.Explorer;

/// <summary>The pages and data of the explorer, for a browser on this computer only.</summary>
/// <remarks>
/// A capture can hold private data, so the server listens on the loopback address alone. Other web pages in the same
/// browser can still send it requests: the Host header must name this server, which stops a page whose name was
/// pointed at 127.0.0.1, and a request that changes something must come from our own page.
/// </remarks>
internal static class ExplorerServer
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

    /// <param name="workspace">Disposed by the caller.</param>
    /// <param name="port">0 for any that is free.</param>
    public static async Task<(WebApplication App, Uri Address)> Start(Workspace workspace, int port)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, port);
            kestrel.Limits.MaxRequestBodySize = null; // a capture is hundreds of megabytes
            kestrel.AddServerHeader = false;
        });
        builder.Services.AddRoutingCore();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        var app = builder.Build();
        Uri? address = null;
        app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            headers.CacheControl = "no-store";

            var host = context.Request.Host;
            var ours = address is not null && host.Port == address.Port && host.Host is "127.0.0.1" or "localhost";
            var reads = HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method);
            if (!ours || (!reads && context.Request.Headers.Origin != $"http://{host}"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await next();
        });
        app.UseRouting();
        Map(app, workspace);
        app.UseEndpoints(_ => { });

        await app.StartAsync();
        address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        return (app, address);
    }

    private static void Map(WebApplication app, Workspace workspace)
    {
        app.MapGet("/", context => Page(context, "index.html"));
        app.MapGet("/web/{name}", context => Page(context, (string)context.Request.RouteValues["name"]!));

        app.MapGet("/api/status", context => Send(context, workspace.Status));
        app.MapPost("/api/open", context => Upload(context, workspace));

        app.MapGet("/api/capture", context => Send(context, workspace.With(Overview)));
        app.MapGet("/api/objects", context => Send(context, workspace.With(capture => Objects(capture, context.Request.Query))));
        app.MapGet("/api/search", context => Send(context, workspace.With(capture => Search(capture, context.Request.Query))));
        app.MapGet("/api/object", context =>
        {
            var key = Text(context, "key") ?? "";
            return Send(context, workspace.With(capture => Object(capture, key)));
        });
        app.MapGet("/api/usedby", context =>
        {
            var (key, limit) = (Text(context, "key") ?? "", Number(context.Request.Query, "limit", 100, 1, 100_000));
            return Send(context, workspace.With(capture => UsedBy(capture, key, limit)));
        });

        // As canonical JSON writes them, so that what is copied or saved here is what any other sRvt tool gives.
        app.MapGet("/api/json/object", context => SendText(context, workspace.With(capture => capture.ObjectJson(Text(context, "key") ?? ""))));
        app.MapGet("/api/json/shape", context => SendText(context, workspace.With(capture => capture.ShapeJson(Text(context, "hash") ?? ""))));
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

    private static object Objects(OpenCapture capture, IQueryCollection query)
    {
        var filter = new ObjectFilter
        {
            Class = query["class"].FirstOrDefault(),
            Category = query["category"].FirstOrDefault(),
            Text = query["q"].FirstOrDefault(),
            Stubs = query["stubs"] != "0",
            Values = query["value"].Where(v => v is not null).Take(CaptureIndex.MaxValueTests).Select(v => Test(v!)).ToList()
        };
        var (rows, total) = capture.Find(filter, Number(query, "offset", 0, 0, int.MaxValue), Number(query, "limit", 200, 1, MostRows));
        return new { rows, total };
    }

    private static object Search(OpenCapture capture, IQueryCollection query) =>
        capture.Search(query["q"].FirstOrDefault() ?? "", query["stubs"] != "0", Number(query, "limit", 300, 1, MostRows));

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
            row, node = Canonical(node), uses = capture.Uses(key), declared = capture.Declared(node),
            parameterNames = capture.SharedNames((node.Parameters ?? []).Concat(typeParameters)),
            type = type is null ? null : new { row = type, parameters = Canonical(typeParameters) }
        };
    }

    /// <summary>A part of a capture as the file has it, to go inside an answer.</summary>
    private static JsonElement Canonical<T>(T value) => JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(value));

    private static object UsedBy(OpenCapture capture, string key, int limit)
    {
        var page = capture.UsedBy(key, limit);
        return new { items = page.Items.Select(r => new { row = ObjectRow.Of(r.Source), r.Path }), more = page.HasMore };
    }

    private static async Task Upload(HttpContext context, Workspace workspace)
    {
        var name = Path.GetFileName((Text(context, "name") ?? "").Replace('\\', '/'));
        foreach (var odd in Path.GetInvalidFileNameChars())
            name = name.Replace(odd, '_');
        if (name.Trim('.', ' ').Length == 0)
            name = "capture.project.json";

        var work = workspace.NewWorkFolder();
        // A folder of its own, so no name can be that of another file in the work folder.
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(work.Path, "file")).FullName, name);
        try
        {
            await using var file = new FileStream(path, FileMode.CreateNew);
            await context.Request.Body.CopyToAsync(file, context.RequestAborted);
        }
        catch
        {
            work.Dispose();
            throw;
        }

        if (!workspace.TryOpen(path, work))
            context.Response.StatusCode = StatusCodes.Status409Conflict;
        await Send(context, workspace.Status);
    }

    private static async Task Page(HttpContext context, string name)
    {
        await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("web/" + name);
        if (stream is null || !ContentTypes.TryGetValue(Path.GetExtension(name), out var type))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.ContentType = type;
        await stream.CopyToAsync(context.Response.Body);
    }

    private static Task Send(HttpContext context, object? value)
    {
        if (value is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        return SendText(context, JsonSerializer.Serialize(value, Json));
    }

    private static Task SendText(HttpContext context, string? json)
    {
        if (json is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsync(json);
    }

    private static string? Text(HttpContext context, string name) => context.Request.Query[name].FirstOrDefault();

    private static int Number(IQueryCollection query, string name, int otherwise, int least, int most) =>
        int.TryParse(query[name], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? Math.Clamp(number, least, most) : otherwise;
}
