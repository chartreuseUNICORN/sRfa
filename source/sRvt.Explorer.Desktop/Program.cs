using Microsoft.Web.WebView2.Core;

namespace sRvt.Explorer;

internal static class Program
{
    private const string Title = "sRvt explorer";

    [STAThread]
    public static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length > 1 || (args.Length == 1 && !File.Exists(args[0])))
        {
            MessageBox.Show(args.Length > 1 ? "Usage: srvt-explorer [<capture>]" : $"No such file: {args[0]}", Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }

        // The window is gone before the capture is closed, which can take a moment.
        using var workspace = new Workspace();
        if (args.Length == 1)
            workspace.TryOpen(args[0], workspace.NewWorkFolder());

        using var window = new ExplorerWindow(workspace);
        Application.Run(window);
        return window.Failure is null ? 0 : Fail(window.Failure);
    }

    private static int Fail(Exception failure)
    {
        var why = failure is WebView2RuntimeNotFoundException
            ? "The explorer needs the Microsoft Edge WebView2 Runtime, which this computer does not have. Windows 11 comes with it; for "
              + "Windows 10 it is a free download from Microsoft."
            : failure.Message;
        MessageBox.Show(why, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        return 1;
    }
}
