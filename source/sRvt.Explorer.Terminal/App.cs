using System.Globalization;
using sRvt.Explorer.Browsing;

namespace sRvt.Explorer.Terminal;

/// <summary>The program without the terminal: takes keys, and draws on a canvas.</summary>
internal sealed class App(Workspace workspace, Action<string> copy)
{
    /// <summary>Where the keys go.</summary>
    private enum Typing
    {
        Nothing,
        Filter,
        Command
    }

    /// <summary>How long the first of two keys waits for the second.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(1);

    private readonly Dictionary<int, PanelView> _views = [];
    private Panels? _panels;
    private Finder? _finder;
    private TextPopup? _popup;
    private Typing _typing;
    private string _text = "";
    private (string Key, DateTime At)? _first;
    private string _said = "";
    private Area _area = new(0, 0, 80, 24);

    public bool HasEnded { get; private set; }

    /// <summary>Whether the screen changes without a key.</summary>
    public bool IsBusy => workspace.Status.State == "opening";

    /// <summary>What the panels show, for a test.</summary>
    public Panels? Panels => _panels;

    // ---- keys ----

    public void Press(ConsoleKeyInfo key)
    {
        var name = Keys.Name(key);
        _said = "";
        var first = _first is { } pressed && DateTime.UtcNow - pressed.At < Wait ? pressed.Key : "";
        _first = null;

        if (Keys.Find(name) == Command.Quit)
            HasEnded = true;
        else if (_popup is not null)
            PressPopup(name);
        else if (_finder is not null)
            PressFinder(_finder, key, name);
        else if (_typing != Typing.Nothing)
            PressText(key, name);
        else if (Keys.Find(first + name) is { } command)
            Do(command);
        else if (Keys.Find(name) is { } alone)
            Do(alone);
        else if (Keys.IsStart(name))
            _first = (name, DateTime.UtcNow);
        else if (_panels is not null && name.Length > 1 && (name.StartsWith("ctrl+", StringComparison.Ordinal) || name.StartsWith("alt+", StringComparison.Ordinal)) && name[^1] is >= '1' and <= '9')
            _panels.Go(name[^1] - '0');
    }

    private void PressPopup(string name)
    {
        switch (Keys.Find(name))
        {
            case Command.Down: _popup!.Move(1); break;
            case Command.Up: _popup!.Move(-1); break;
            case Command.HalfPageDown: _popup!.MovePage(1); break;
            case Command.HalfPageUp: _popup!.MovePage(-1); break;
            case Command.Copy: break;
            default: _popup = null; break;
        }
    }

    private void PressFinder(Finder finder, ConsoleKeyInfo key, string name)
    {
        switch (name)
        {
            case "esc" or "ctrl+w": _finder = null; break;
            case "down" or "ctrl+n": finder.Move(1); break;
            case "up" or "ctrl+p": finder.Move(-1); break;
            case "enter" or "ctrl+enter" or "tab":
                if (finder.Chosen is not { } row)
                    break;
                if (name == "enter" || Split(null))
                    _panels!.Active.GoTo(row);
                _finder = null;
                break;
            default:
                if (Edit(finder.Query, key, name) is { } query)
                    finder.Type(query);
                break;
        }
    }

    private void PressText(ConsoleKeyInfo key, string name)
    {
        var panel = _panels?.Active;
        switch (name)
        {
            case "esc":
                if (_typing == Typing.Filter)
                    panel!.Filter("");
                _typing = Typing.Nothing;
                return;
            case "enter":
                var (typing, text) = (_typing, _text.Trim());
                _typing = Typing.Nothing;
                if (typing == Typing.Command)
                    Run(text);
                return;
            case "backspace" when _text == "":
                _typing = Typing.Nothing;
                return;
            case "down" or "up" when _typing == Typing.Filter:
                panel!.Move(panel.Cursor + (name == "down" ? 1 : -1));
                return;
        }

        if (Edit(_text, key, name) is not { } edited)
            return;
        _text = edited;
        if (_typing == Typing.Filter)
            panel!.Filter(_text);
        // As on the desktop: this is a command as soon as it is typed.
        else if (_text == "?")
        {
            _typing = Typing.Nothing;
            Find("");
        }
    }

    /// <summary>A text after a key. Null when the key does nothing to it.</summary>
    private static string? Edit(string text, ConsoleKeyInfo key, string name) => name switch
    {
        "backspace" => text == "" ? null : text[..^(text.Length > 1 && char.IsSurrogatePair(text, text.Length - 2) ? 2 : 1)],
        "ctrl+u" => "",
        _ => char.IsControl(key.KeyChar) || (key.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt)) is ConsoleModifiers.Control or ConsoleModifiers.Alt
            ? null : text + key.KeyChar
    };

    // ---- commands ----

    private void Do(Command command)
    {
        switch (command)
        {
            case Command.Help: _popup = new TextPopup("Keys", HelpText()); return;
            case Command.CommandLine: (_typing, _text) = (Typing.Command, ""); return;
        }

        if (_panels is null)
        {
            Say("Open a capture first: type :open and its path.");
            return;
        }

        var panel = _panels.Active;
        var half = Math.Max(1, ViewOf(_panels.ActiveNumber).Height / 2);
        switch (command)
        {
            case Command.Down: panel.Move(panel.Cursor + 1); break;
            case Command.Up: panel.Move(panel.Cursor - 1); break;
            case Command.HalfPageDown: panel.Move(panel.Cursor + half); break;
            case Command.HalfPageUp: panel.Move(panel.Cursor - half); break;
            case Command.First: panel.Move(0); break;
            case Command.Last: panel.Move(int.MaxValue); break;
            case Command.Open: Open(panel); break;
            case Command.OpenBeside:
                if (panel.Row?.Opens is null)
                    Say("This row opens nothing.");
                else if (Split(null))
                    _panels.Active.Open();
                break;
            case Command.Back: panel.Back(); break;
            case Command.Home: panel.GoHome(); break;
            case Command.NextMode: panel.SetMode(panel.Mode == Mode.Members ? Mode.Parameters : Mode.Members); break;
            case Command.Same:
                if (panel.Row is { Same: { } same } row)
                    panel.Go(new Focus.Same(same), $"{row.Name} = {row.Text}");
                else
                    Say("No search for this row.");
                break;
            case Command.UsedBy:
                if ((panel.View.ObjectKey ?? (panel.Row?.Opens as Focus.Object)?.Key) is { } key)
                    panel.Go(new Focus.UsedBy(key), "Referred to by");
                else
                    Say("No object here.");
                break;
            case Command.Copy: Copy(panel); break;
            case Command.Reload: panel.Show(); break;
            case Command.Filter: (_typing, _text) = (Typing.Filter, panel.Current.Filter); break;
            case Command.Cancel: panel.Filter(""); break;
            case Command.GoLeft: _panels.Go(Side.Left); break;
            case Command.GoDown: _panels.Go(Side.Down); break;
            case Command.GoUp: _panels.Go(Side.Up); break;
            case Command.GoRight: _panels.Go(Side.Right); break;
            case Command.SwapLeft: _panels.Swap(Side.Left); break;
            case Command.SwapDown: _panels.Swap(Side.Down); break;
            case Command.SwapUp: _panels.Swap(Side.Up); break;
            case Command.SwapRight: _panels.Swap(Side.Right); break;
            case Command.SplitBeside: Split(true); break;
            case Command.SplitBelow: Split(false); break;
            case Command.Grow: _panels.Grow(0.05); break;
            case Command.Shrink: _panels.Grow(-0.05); break;
            case Command.Alone: _panels.Alone(); break;
            case Command.Only: _panels.Only(); break;
            case Command.ClosePanel:
                if (!_panels.Close())
                    Say("This is the only panel. Ctrl+q ends the program.");
                break;
            case Command.Find: Find(""); break;
        }
    }

    private void Run(string text)
    {
        var (name, rest) = text.Split(' ', 2) is [var word, var more] ? (word, more.Trim()) : (text, "");
        switch (name)
        {
            case "": break;
            case "open" or "e": OpenFile(rest); break;
            case "q" or "close": Do(Command.ClosePanel); break;
            case "qa" or "quit": HasEnded = true; break;
            case "help": Do(Command.Help); break;
            case "home": Do(Command.Home); break;
            case "m" or "p" when _panels is not null: _panels.Active.SetMode(name == "m" ? Mode.Members : Mode.Parameters); break;
            case "vs": Do(Command.SplitBeside); break;
            case "sp": Do(Command.SplitBelow); break;
            case "only": Do(Command.Only); break;
            default: Find(text); break;
        }
    }

    private void Open(Panel panel)
    {
        if (panel.Row is not { } row || panel.Open())
            return;
        if (ViewOf(_panels!.ActiveNumber).IsCut)
            _popup = new TextPopup(row.Name, row.Hint is { Length: > 0 } hint ? $"{row.Text}\n\n{hint}" : row.Text);
        else
            Say("This value has nothing more to open.");
    }

    private void Copy(Panel panel)
    {
        string? json = null;
        try
        {
            json = panel.View.Json?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Say($"Could not read it: {ex.Message}");
            return;
        }

        if (json is null)
        {
            Say("Nothing here to copy as JSON.");
            return;
        }

        copy(json);
        Say("Sent to the clipboard as JSON.");
    }

    private void Find(string query)
    {
        if (_panels is null)
            Say("Open a capture first: type :open and its path.");
        else
            workspace.With(capture => _finder = new Finder(capture, query));
    }

    /// <summary>Divide the active panel, when both halves have room.</summary>
    /// <param name="sideBySide">Null: along its longer side.</param>
    private bool Split(bool? sideBySide)
    {
        const int Narrow = 30, Low = 7;
        var at = _panels!.Tiling.Places(_area)[_panels.ActiveNumber];
        bool Fits(bool beside) => beside ? at.Width / 2 >= Narrow : at.Height / 2 >= Low;
        // A cell is about twice as high as it is wide.
        var longer = at.Width >= at.Height * 2;
        var way = sideBySide ?? (Fits(longer) ? longer : !longer);
        if (!Fits(way))
            Say("No room for another panel here.");
        else if (!_panels.Split(way))
            Say($"{Browsing.Panels.Most} panels are the most.");
        else
            return true;
        return false;
    }

    private void OpenFile(string path)
    {
        // A path that is dropped on a terminal can have quotes around it.
        path = path.Trim('"', '\'');
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        if (path == "")
            Say("Type the path of the capture after :open.");
        else if (!File.Exists(path))
            Say($"No such file: {path}");
        else if (IsBusy)
            Say("Another capture is being opened. Wait until it is done.");
        else
        {
            // They read from the capture that is about to be closed.
            (_panels, _finder) = (null, null);
            _views.Clear();
            workspace.TryOpen(path, workspace.NewWorkFolder());
        }
    }

    private void Say(string text) => _said = text;

    private static string HelpText() => string.Join('\n', Keys.All.Where(k => k.Keys != "" && k.Text != "").Select(k => $"{k.Keys,-26}{k.Text}")
        .Append($"{"ctrl+1 to 9, alt+1 to 9",-26}panel by its number").Append("")
        .Append("Commands: :open <path>  :home  :m  :p  :vs  :sp  :only  :q  :qa  :help")
        .Append("Any other text after : finds an object by name or ElementId.")
        .Append("Bold opens. An [ElementId] is worked out from the UniqueId, and can be wrong in a workshared model."));

    // ---- drawing ----

    public Canvas Draw(int width, int height)
    {
        var canvas = new Canvas(Math.Max(1, width), Math.Max(1, height));
        _area = new Area(0, 0, canvas.Width, Math.Max(1, canvas.Height - 1));
        var status = workspace.Status;
        if (_panels is null && status.State == "open")
            workspace.With(capture => _panels = new Panels(capture));

        if (_panels is null)
            DrawStart(canvas, status);
        else
        {
            foreach (var (number, area) in _panels.Places(_area))
            {
                var active = number == _panels.ActiveNumber;
                ViewOf(number).Draw(canvas, area, number, active, active && _typing == Typing.Filter ? _text : null);
            }
        }

        DrawStatus(canvas);
        _finder?.Draw(canvas);
        _popup?.Draw(canvas);
        return canvas;
    }

    private PanelView ViewOf(int number)
    {
        var panel = _panels!.All[number];
        // The number of a closed panel is given to a new one.
        if (!_views.TryGetValue(number, out var view) || view.Panel != panel)
            _views[number] = view = new PanelView(panel);
        return view;
    }

    private static void DrawStart(Canvas canvas, WorkspaceStatus status)
    {
        var (title, text) = status.State switch
        {
            "opening" => ($"Opening {status.Name}", $"Reading and indexing it, {(status.Seconds ?? 0).ToString("0", CultureInfo.InvariantCulture)} s so far. A very large capture can take a minute."),
            "failed" => ($"{status.Name} could not be opened", status.Error ?? ""),
            _ => ("No capture is open", "Type :open and the path of a .project.zip, .project.json or .project.json.gz file.")
        };
        canvas.Write(2, 1, title, Theme.Opens, canvas.Width - 1);
        canvas.Write(2, 3, text, status.State == "failed" ? Theme.Note : Theme.Plain, canvas.Width - 1);
    }

    private void DrawStatus(Canvas canvas)
    {
        var y = canvas.Height - 1;
        canvas.Fill(0, y, canvas.Width, Theme.Status);
        if (_typing == Typing.Command)
        {
            canvas.Write(0, y, $":{_text}█", Theme.Status, canvas.Width);
            return;
        }

        var x = 0;
        if (_panels is not null)
        {
            var alone = _panels.IsAlone ? " alone" : "";
            x = canvas.Write(x, y, $" {workspace.Status.Name} ", Theme.Status, canvas.Width / 2);
            x = canvas.Write(x, y, $" {_panels.ActiveNumber}{alone} ", Theme.StatusPanel, canvas.Width);
            x = canvas.Write(x, y, _panels.Active.Mode == Mode.Members ? " M " : " P ", Theme.StatusMode, canvas.Width);
        }

        const string Hints = ":? find  m mode  ? help ";
        if (_said != "")
            canvas.Write(x + 1, y, _said, Theme.Status, canvas.Width);
        else if (canvas.Width - Hints.Length > x)
            canvas.Write(canvas.Width - Hints.Length, y, Hints, Theme.Status, canvas.Width);
    }
}
