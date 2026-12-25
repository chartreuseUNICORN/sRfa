using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Hosting;
using sRvt.Explorer.Shapes;

namespace sRvt.Explorer;

internal static class Program
{
    private const string Usage = """
        srvt-explorer-dev [<capture>] [--port <number>] [--no-browser] [--settings <folder>]
        srvt-explorer-dev <capture> --check-shapes

        Opens a page in your browser to look through a project capture. Without a capture, choose one in the page.
        Nothing leaves this computer. Press Ctrl+C to stop.

        --check-shapes draws every shape without showing it, and prints how many have the volume and area that Revit
        measured. It prints counts, names of Revit's types and how far off in rough steps, and nothing else.
        """;

    public static async Task<int> Main(string[] args)
    {
        string? capture = null;
        var port = 0;
        var (browser, check) = (true, false);
        string? settings = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--help" or "-h" or "help":
                    Console.WriteLine(Usage);
                    return 0;
                case "--no-browser":
                    browser = false;
                    break;
                case "--check-shapes":
                    check = true;
                    break;
                case "--settings" when i + 1 < args.Length:
                    settings = args[++i];
                    break;
                case "--port" when i + 1 < args.Length && ushort.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var number):
                    port = number;
                    i++;
                    break;
                case var other when capture is null && !other.StartsWith("--", StringComparison.Ordinal):
                    capture = other;
                    break;
                default:
                    Console.Error.WriteLine($"Not understood: {args[i]}\n\n{Usage}");
                    return 2;
            }
        }

        if (capture is not null && !File.Exists(capture))
        {
            Console.Error.WriteLine($"No such file: {capture}");
            return 2;
        }

        if (check && capture is null)
        {
            Console.Error.WriteLine($"--check-shapes needs a capture.\n\n{Usage}");
            return 2;
        }

        using var workspace = new Workspace();
        if (capture is not null)
            workspace.TryOpen(capture, workspace.NewWorkFolder());
        if (check)
        {
            await workspace.Opened();
            Console.WriteLine(workspace.With(ShapeCheck.Run) ?? $"The capture could not be opened. {workspace.Status.Error}");
            return workspace.Status.State == "open" ? 0 : 1;
        }

        try
        {
            var (app, address) = await ExplorerServer.Start(workspace, port, settings);
            await using (app)
            {
                // Closing the console window: the host itself handles only Ctrl+C and a shutdown.
                using var closed = PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal =>
                {
                    signal.Cancel = true;
                    app.Lifetime.StopApplication();
                });
                using var interrupted = PosixSignalRegistration.Create(PosixSignal.SIGINT, signal =>
                {
                    signal.Cancel = true;
                    app.Lifetime.StopApplication();
                });
                using var terminated = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
                {
                    signal.Cancel = true;
                    app.Lifetime.StopApplication();
                });
                Console.WriteLine($"sRvt explorer: {address}\nPress Ctrl+C to stop.");
                if (browser)
                    Show(address);
                await app.WaitForShutdownAsync();
            }

            return 0;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"The explorer could not start: {ex.Message}");
            return 1;
        }
    }

    private static void Show(Uri address)
    {
        try
        {
            Process.Start(new ProcessStartInfo(address.ToString()) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            Console.WriteLine("Open that address in your browser.");
        }
    }
}
