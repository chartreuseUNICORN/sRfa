using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace sRvt.Explorer;

/// <summary>
/// Serves the page to a browser on this computer, to work on it and test it where the desktop app cannot run. The
/// desktop app has no server.
/// </summary>
/// <remarks>
/// A capture can hold private data, so the server listens on the loopback address alone. Other web pages in the same
/// browser can still send it requests: the Host header must name this server, which stops a page whose name was
/// pointed at 127.0.0.1, and a request that changes something must come from our own page.
/// </remarks>
internal static class ExplorerServer
{
    /// <param name="workspace">Disposed by the caller.</param>
    /// <param name="port">0 for any that is free.</param>
    /// <param name="settings">The folder of the settings; null for that of the user.</param>
    public static async Task<(WebApplication App, Uri Address)> Start(Workspace workspace, int port, string? settings = null)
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
            foreach (var (name, value) in ExplorerApi.Headers)
                context.Response.Headers[name] = value;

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
        Map(app, workspace, settings);
        app.UseEndpoints(_ => { });

        await app.StartAsync();
        address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        return (app, address);
    }

    private static void Map(WebApplication app, Workspace workspace, string? settings)
    {
        var api = new ExplorerApi(workspace, Assembly.GetExecutingAssembly(), settings);
        app.MapPost("/api/open", context => Upload(context, workspace, api));
        app.MapPost("/{**path}", context => Send(context, api.Post(context.Request.Path.Value ?? "/", context.Request.QueryString.Value ?? "")));
        app.MapGet("/{**path}", context => Send(context, api.Get(context.Request.Path.Value ?? "/", context.Request.QueryString.Value ?? "")));
    }

    private static async Task Upload(HttpContext context, Workspace workspace, ExplorerApi api)
    {
        var name = Path.GetFileName((context.Request.Query["name"].FirstOrDefault() ?? "").Replace('\\', '/'));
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
        {
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            return;
        }

        await Send(context, api.Get("/api/status", ""));
    }

    private static async Task Send(HttpContext context, ApiAnswer answer)
    {
        context.Response.StatusCode = answer.Status;
        if (answer.ContentType is null)
            return;
        context.Response.ContentType = answer.ContentType;
        await context.Response.Body.WriteAsync(answer.Body);
    }
}
