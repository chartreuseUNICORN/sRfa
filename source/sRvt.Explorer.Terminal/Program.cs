namespace sRvt.Explorer.Terminal;

internal static class Program
{
    private const string Usage = """
        srvt-tui [<capture>]

        Looks through a project capture in the terminal. Press ? for the keys. It has the settings of srvt-explorer.
        For answers in a script, use srvt query and srvt coverage.
        """;

    public static int Main(string[] args)
    {
        if (args is ["--help" or "-h" or "help"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (args.Length > 1 || (args.Length == 1 && args[0].StartsWith("--", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        if (args.Length == 1 && !File.Exists(args[0]))
        {
            Console.Error.WriteLine($"No such file: {args[0]}");
            return 2;
        }

        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("srvt-tui needs a terminal.\n\n" + Usage);
            return 2;
        }

        using var workspace = new Workspace();
        if (args.Length == 1)
            workspace.TryOpen(args[0], workspace.NewWorkFolder());
        using var screen = new Screen();
        var app = new App(workspace, screen.Copy, isDark: Look.IsDark());
        var drawn = (Width: 0, Height: 0);
        var wasBusy = true;
        while (!app.HasEnded)
        {
            // All that is waiting, before it is drawn once: a held key or a paste is many.
            var pressed = false;
            while (!app.HasEnded && Console.KeyAvailable)
            {
                app.Press(Console.ReadKey(intercept: true));
                pressed = true;
            }

            var size = (Width: Console.WindowWidth, Height: Console.WindowHeight);
            var busy = app.IsBusy;
            if (pressed || app.Refresh() || busy || wasBusy || size != drawn)
                screen.Show(app.Draw(size.Width, size.Height));
            (drawn, wasBusy) = (size, busy);
            Thread.Sleep(busy ? 100 : 10);
        }

        return 0;
    }
}
