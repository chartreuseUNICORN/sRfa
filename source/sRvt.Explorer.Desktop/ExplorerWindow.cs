using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace sRvt.Explorer;

/// <summary>The window. It shows the page and answers all that the page asks for, without a server.</summary>
/// <remarks>
/// The page has an address that exists nowhere: names under <c>.invalid</c> are reserved for that. Every request of the
/// page comes to <see cref="Answer"/>, also one to another address, which is refused. So a capture, whose texts can come
/// from anyone, cannot make the page reach the network.
/// </remarks>
internal sealed class ExplorerWindow : Form
{
    private const string Origin = "https://srvt-explorer.invalid";

    private readonly Workspace _workspace;
    private readonly ExplorerApi _api;
    private bool _dark;
    private readonly WebView2 _view = new() { Dock = DockStyle.Fill };

    /// <param name="workspace">Disposed by the caller, after the window.</param>
    public ExplorerWindow(Workspace workspace)
    {
        _workspace = workspace;
        _api = new ExplorerApi(workspace, Assembly.GetExecutingAssembly());
        Text = "sRvt explorer";
        ClientSize = new Size(1400, 900);
        MinimumSize = new Size(480, 320);
        StartPosition = FormStartPosition.CenterScreen;
        using (var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("explorer.ico")!)
            Icon = new Icon(icon);

        // The colors of the page, so that nothing flashes before it is there.
        var theme = ExplorerSettings.Load().ThemeFor(IsDark);
        _dark = theme.Type == "dark";
        BackColor = _view.DefaultBackgroundColor = ColorTranslator.FromHtml(theme.Colors["bg"][..Math.Min(7, theme.Colors["bg"].Length)]);
        Controls.Add(_view);
    }

    /// <summary>Why the page could not be shown. The window has then closed itself.</summary>
    public Exception? Failure { get; private set; }

    private static bool IsDark =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetTitleBar();
    }

    private void SetTitleBar()
    {
        var dark = _dark ? 1 : 0;
        // A Windows that does not know it leaves the title bar light.
        _ = DwmSetWindowAttribute(Handle, UseImmersiveDarkMode, ref dark, sizeof(int));
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            await ShowPage();
        }
        catch (Exception ex)
        {
            Failure = ex;
            Close();
        }
    }

    private async Task ShowPage()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sRvt", "explorer");
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: folder);
        var options = environment.CreateCoreWebView2ControllerOptions();
        // The history holds names from the capture, which must not stay on the disk.
        options.IsInPrivateModeEnabled = true;
        await _view.EnsureCoreWebView2Async(environment, options);

        var core = _view.CoreWebView2;
        // Ctrl+W, Ctrl+F and the like go to the page. Copy and paste still work.
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
#if !DEBUG
        core.Settings.AreDevToolsEnabled = false;
#endif
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, request) => Answer(environment, request);
        core.NavigationStarting += (_, navigation) => navigation.Cancel = !IsOurs(navigation.Uri);
        core.NewWindowRequested += (_, opened) => opened.Handled = true;
        core.DocumentTitleChanged += (_, _) => Text = core.DocumentTitle;
        core.WebMessageReceived += (_, message) => Told(message);
        core.ProcessFailed += (_, failed) =>
        {
            if (failed.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                core.Reload();
        };
        core.Navigate(Origin + "/");
        _view.Focus();
    }

    private static bool IsOurs(string address) => address.StartsWith(Origin + "/", StringComparison.Ordinal);

    private async void Answer(CoreWebView2Environment environment, CoreWebView2WebResourceRequestedEventArgs request)
    {
        var deferral = request.GetDeferral();
        try
        {
            var answer = new ApiAnswer(403, null, []);
            if (IsOurs(request.Request.Uri) && request.Request.Method is "GET" or "POST")
            {
                // Read here, as only the thread of the window may.
                var (address, posts) = (new Uri(request.Request.Uri), request.Request.Method == "POST");
                try
                {
                    // Not on the thread of the window, which a large object would hold up.
                    answer = await Task.Run(() => posts
                        ? _api.Post(address.AbsolutePath, address.Query) : _api.Get(address.AbsolutePath, address.Query));
                }
                catch (Exception)
                {
                    answer = new ApiAnswer(500, null, []);
                }
            }

            if (IsDisposed)
                return;
            var headers = ExplorerApi.Headers.Select(h => $"{h.Key}: {h.Value}");
            if (answer.ContentType is not null)
                headers = headers.Append($"Content-Type: {answer.ContentType}");
            request.Response = environment.CreateWebResourceResponse(
                new MemoryStream(answer.Body), answer.Status, answer.Status == 200 ? "OK" : "Failed", string.Join("\r\n", headers));
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            // The window closed while the answer was being read.
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>The page asks for a file to be chosen, or gives one that was dropped on it. It is opened where it is, not copied.</summary>
    private void Told(CoreWebView2WebMessageReceivedEventArgs message)
    {
        if (!IsOurs(message.Source))
            return;
        switch (message.TryGetWebMessageAsString())
        {
            case "choose":
                // After this event has ended: the page stands still while one is handled, and a dialog is long.
                BeginInvoke(Choose);
                break;
            case "dark" or "light":
                _dark = message.TryGetWebMessageAsString() == "dark";
                SetTitleBar();
                break;
            case "quit":
                // Also after this event, as the page would go away within its own message.
                BeginInvoke(Close);
                break;
            case "drop" when message.AdditionalObjects is [CoreWebView2File file, ..]:
                Open(file.Path);
                break;
        }
    }

    private void Choose()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Open a project capture",
            Filter = "Project captures|*.project.zip;*.project.json;*.project.json.gz|All files|*.*"
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            Open(dialog.FileName);
    }

    private void Open(string path) =>
        _view.CoreWebView2.PostWebMessageAsString(_workspace.TryOpen(path, _workspace.NewWorkFolder()) ? "opening" : "busy");

    private const int UseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
