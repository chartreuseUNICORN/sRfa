using System.Globalization;
using sRvt.Explorer.Browsing;

namespace sRvt.Explorer.Terminal;

/// <summary>The program without the terminal: takes keys, and draws on a canvas.</summary>
internal sealed class App
{
    /// <summary>Where the keys go when no popup has them.</summary>
    private enum Typing
    {
        Nothing,
        Filter,
        Command
    }

    private readonly Workspace _workspace;
    private readonly Action<string> _copy;
    private readonly string? _settingsFolder;
    private readonly bool _isDark;

    /// <summary>What each command does. It gives false when it does not apply now.</summary>
    private readonly Dictionary<string, Func<string?, bool>> _commands;

    private readonly Dictionary<int, PanelView> _views = [];
    private ExplorerSettings _settings = null!;
    private Keymap _keymap = null!;
    private Look _look = null!;
    private string _settingsStamp = "";
    private DateTime _settingsRead;
    private string? _theme; // over that of the settings, until the program ends
    private Panels? _panels;
    private Finder? _finder;
    private TextPopup? _popup;
    private Typing _typing;
    private string _text = "";
    private (Panel Panel, int Cursor)? _seeking; // where a jump began, while its pattern is typed
    private string _said = "";
    private Area _area = new(0, 0, 80, 24);

    /// <param name="settingsFolder">Null for that of the user.</param>
    /// <param name="isDark">Whether the theme for <c>auto</c> is the dark one.</param>
    public App(Workspace workspace, Action<string> copy, string? settingsFolder = null, bool isDark = true)
    {
        (_workspace, _copy, _settingsFolder, _isDark) = (workspace, copy, settingsFolder ?? ExplorerSettings.DefaultFolder, isDark);
        _commands = Commands();
        ReadSettings();
    }

    /// <summary>The ids of the commands that the terminal has.</summary>
    public IReadOnlyCollection<string> CommandIds => _commands.Keys;

    public bool HasEnded { get; private set; }

    /// <summary>Whether the screen changes without a key.</summary>
    public bool IsBusy => _workspace.Status.State == "opening";

    /// <summary>What the panels show, for a test.</summary>
    public Panels? Panels => _panels;

    // ---- keys ----

    public void Press(ConsoleKeyInfo key)
    {
        _said = "";
        if (Keymap.NameOf(key) is { } name && _keymap.Press(name, Contexts(), (id, args) => Run(id, args?.ToString())))
            return;
        if (_popup is not null)
            return;
        if (_finder is not null)
        {
            if (Edit(_finder.Query, key) is { } query)
                _finder.Type(query);
        }
        else if (_typing != Typing.Nothing && Edit(_text, key) is { } edited)
        {
            _text = edited;
            if (_typing == Typing.Filter)
                _panels!.Active.Filter(_text);
            else if (_text.StartsWith('/') || _seeking is not null)
                SeekTyped();
            // As on the desktop: this is a command as soon as it is typed.
            else if (_text == "?")
            {
                _typing = Typing.Nothing;
                Run("find.toggle", null);
            }
        }
    }

    /// <summary>The names in a <c>when</c> that hold now.</summary>
    private HashSet<string> Contexts()
    {
        var zone = _popup is not null ? "help" : _typing == Typing.Command ? "command" : _finder is not null ? "find" : _typing == Typing.Filter ? "filter" : "view";
        var contexts = new HashSet<string>(StringComparer.Ordinal) { "terminal", zone };
        if (zone is "command" or "find" or "filter")
        {
            contexts.Add("typing");
            if ((zone == "find" ? _finder!.Query : _text) != "")
                contexts.Add("text");
        }

        return contexts;
    }

    /// <summary>A text after a key. Null when the key does nothing to it.</summary>
    private static string? Edit(string text, ConsoleKeyInfo key)
    {
        if (key.Key == ConsoleKey.Backspace)
            return text == "" ? null : text[..^(text.Length > 1 && char.IsSurrogatePair(text, text.Length - 2) ? 2 : 1)];
        var held = key.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt);
        // Both together type a sign on many keyboards.
        return char.IsControl(key.KeyChar) || held is ConsoleModifiers.Control or ConsoleModifiers.Alt ? null : text + key.KeyChar;
    }

    // ---- commands ----

    private bool Run(string id, string? argument) => _commands.TryGetValue(id, out var run) && run(argument);

    private Dictionary<string, Func<string?, bool>> Commands()
    {
        var commands = new Dictionary<string, Func<string?, bool>>(StringComparer.Ordinal)
        {
            ["command.open"] = _ => Did(() => (_typing, _text) = (Typing.Command, "")),
            ["rows.seek"] = text => WithPanel(p =>
            {
                if (string.IsNullOrEmpty(text))
                    (_typing, _text) = (Typing.Command, "/");
                else
                    Seek(p, text, p.Cursor);
            }),
            ["rows.nextMatch"] = _ => WithPanel(p => NextMatch(p, 1)),
            ["rows.previousMatch"] = _ => WithPanel(p => NextMatch(p, -1)),
            ["command.run"] = _ => Did(RunTyped),
            ["cancel"] = _ => Cancel(),
            ["help.toggle"] = _ => Did(() => _popup = _popup is null ? new TextPopup("Keys", HelpText()) : null),
            ["app.quit"] = _ => Did(() => HasEnded = true),
            ["capture.open"] = path => Did(() => OpenFile(path ?? "")),
            ["settings.open"] = _ => Did(() => EditFile(ExplorerSettings.SettingsFile)),
            ["keybindings.open"] = _ => Did(() => EditFile(ExplorerSettings.KeybindingsFile)),
            ["settings.reload"] = _ => Did(ReadSettings),
            ["theme.use"] = name => Did(() => UseTheme(name ?? "")),
            ["find.toggle"] = _ => Did(() => Find(null)),
            ["filter.keep"] = _ => Did(() => _typing = Typing.Nothing),
            ["filter.open"] = _ => WithPanel(p => (_typing, _text) = (Typing.Filter, p.Current.Filter)),
            ["rows.down"] = _ => Move(p => p.Move(1), p => p.Move(p.Cursor + 1)),
            ["rows.up"] = _ => Move(p => p.Move(-1), p => p.Move(p.Cursor - 1)),
            ["rows.halfDown"] = _ => Move(p => p.MovePage(1), p => p.Move(p.Cursor + Half())),
            ["rows.halfUp"] = _ => Move(p => p.MovePage(-1), p => p.Move(p.Cursor - Half())),
            ["rows.first"] = _ => Move(p => p.Move(-int.MaxValue / 2), p => p.Move(0)),
            ["rows.last"] = _ => Move(p => p.MoveToEnd(), p => p.Move(int.MaxValue)),
            ["rows.open"] = _ => WithPanel(Open),
            ["rows.same"] = _ => WithPanel(Same),
            ["rows.usedBy"] = _ => WithPanel(UsedBy),
            ["rows.copy"] = _ => WithPanel(Copy),
            ["path.back"] = _ => WithPanel(p => p.Back()),
            ["path.home"] = _ => WithPanel(p => p.GoHome()),
            ["mode.next"] = _ => WithPanel(p => p.SetMode(p.Mode == Mode.Members ? Mode.Parameters : Mode.Members)),
            ["mode.members"] = _ => WithPanel(p => p.SetMode(Mode.Members)),
            ["mode.parameters"] = _ => WithPanel(p => p.SetMode(Mode.Parameters)),
            ["capture.reload"] = _ => WithPanel(p => p.Show()),
            ["panels.openBeside"] = _ => _finder is null ? WithPanel(OpenBeside) : Did(() => OpenFound(beside: true)),
            ["panels.splitRight"] = _ => WithPanel(_ => Split(true)),
            ["panels.splitDown"] = _ => WithPanel(_ => Split(false)),
            ["panels.larger"] = _ => WithPanel(_ => _panels!.Grow(0.05)),
            ["panels.smaller"] = _ => WithPanel(_ => _panels!.Grow(-0.05)),
            ["panels.zoom"] = _ => WithPanel(_ => _panels!.Alone()),
            ["panels.only"] = _ => WithPanel(_ => _panels!.Only()),
            ["panels.close"] = _ => WithPanel(_ => ClosePanel()),
            ["panels.go"] = number => WithPanel(_ => _panels!.Go(int.TryParse(number, out var wanted) ? wanted : 0)),
            ["find.open"] = _ => WithFinder(_ => OpenFound(beside: false)),
            ["find.down"] = _ => WithFinder(f => f.Move(1)),
            ["find.up"] = _ => WithFinder(f => f.Move(-1)),
            ["find.halfDown"] = _ => WithFinder(f => f.MoveFar(10)),
            ["find.halfUp"] = _ => WithFinder(f => f.MoveFar(-10)),
            ["find.pageDown"] = _ => WithFinder(f => f.MoveFar(20)),
            ["find.pageUp"] = _ => WithFinder(f => f.MoveFar(-20)),
            ["find.first"] = _ => WithFinder(f => f.MoveFar(-1000)),
            ["find.last"] = _ => WithFinder(f => f.MoveFar(1000))
        };
        foreach (var side in Enum.GetValues<Side>())
        {
            commands[$"panels.go{side}"] = _ => WithPanel(_ => _panels!.Go(side));
            commands[$"panels.swap{side}"] = _ => WithPanel(_ => _panels!.Swap(side));
        }

        return commands;

        int Half() => Math.Max(1, ViewOf(_panels!.ActiveNumber).Height / 2);
        bool Move(Action<TextPopup> popup, Action<Panel> panel) => _popup is null ? WithPanel(panel) : Did(() => popup(_popup));
        bool WithFinder(Action<Finder> act) => _finder is not null && Did(() => act(_finder));

        bool WithPanel(Action<Panel> act) => Did(() =>
        {
            if (_panels is null)
                Say("Open a capture first: type :open and its path.");
            else
                act(_panels.Active);
        });

        static bool Did(Action act)
        {
            act();
            return true;
        }
    }

    private bool Cancel()
    {
        if (_popup is not null)
            _popup = null;
        else if (_typing == Typing.Command)
        {
            _typing = Typing.Nothing;
            StopSeeking();
        }
        else if (_finder is not null)
            _finder = null;
        else if (_panels is { Active: var panel } && (_typing == Typing.Filter || panel.Current.Filter != ""))
        {
            _typing = Typing.Nothing;
            panel.Filter("");
        }
        else if (_panels?.Active.Sought is not null)
            _panels.Active.StopSeeking();
        else
            return false;
        return true;
    }

    /// <summary>What was typed after a colon: a command by one of its names or its id, or else something to find.</summary>
    private void RunTyped()
    {
        _typing = Typing.Nothing;
        if (_text.StartsWith('/') && _panels is not null)
        {
            // Again from where it began, so that Enter goes to the match that is shown.
            Seek(_panels.Active, _text[1..], _seeking?.Cursor ?? _panels.Active.Cursor);
            _seeking = null;
            return;
        }

        var text = _text.Trim();
        if (text == "")
            return;
        var (name, rest) = text.Split(' ', 2) is [var word, var more] ? (word, more.Trim()) : (text, null);
        var command = _settings.Commands.FirstOrDefault(c => c.Id.Equals(name, StringComparison.OrdinalIgnoreCase) || c.Names?.Contains(name, StringComparer.OrdinalIgnoreCase) == true);
        // On the desktop a dialog asks for the file.
        if (command is not null && (rest is null || command.Argument is not null || command.Id == "capture.open"))
        {
            if (!_commands.ContainsKey(command.Id))
                Say($"Only the desktop explorer has this: {command.Title}.");
            else
                Run(command.Id, rest);
        }
        else
            Find(text);
    }

    // ---- jumping to a row ----

    /// <summary>Goes along with the pattern as it is typed, from where the cursor was.</summary>
    private void SeekTyped()
    {
        if (_panels is null)
            return;
        if (!_text.StartsWith('/'))
        {
            StopSeeking();
            return;
        }

        _seeking ??= (_panels.Active, _panels.Active.Cursor);
        var (panel, cursor) = _seeking.Value;
        var pattern = RowPattern.Parse(_text[1..]);
        // One that is not finished, such as "(a", leaves the cursor at the last match.
        if (pattern is null && _text.Length > 1)
            return;
        if (pattern is null || !panel.Seek(pattern, cursor))
        {
            panel.StopSeeking();
            panel.Move(cursor);
        }
    }

    /// <summary>Back to where the cursor was before a pattern was typed.</summary>
    private void StopSeeking()
    {
        if (_seeking is not { } from)
            return;
        from.Panel.StopSeeking();
        from.Panel.Move(from.Cursor);
        _seeking = null;
    }

    private void Seek(Panel panel, string text, int from)
    {
        // Without a pattern, the last one again.
        if (text == "")
            NextMatch(panel, 1);
        else if (RowPattern.Parse(text) is not { } pattern)
            Say($"This is no regular expression: {text}");
        else
        {
            panel.Seek(pattern, from);
            NextMatch(panel, 1, from);
        }
    }

    private void NextMatch(Panel panel, int way, int? from = null)
    {
        if (panel.Sought is not { } pattern)
            Say($"Nothing to look for yet. {HintOf("rows.seek")} starts a jump.");
        else if (panel.NextMatch(way, from) is { Count: > 0 } match)
            Say($"{match.Number} of {match.Count} {(match.Count == 1 ? "match" : "matches")}");
        else
            Say($"No row matches {pattern.Text}");
    }

    private void OpenBeside(Panel panel)
    {
        if (panel.Row?.Opens is null)
            Say("This row opens nothing.");
        else if (Split(null))
        {
            _typing = Typing.Nothing;
            _panels!.Active.Open();
        }
    }

    private void OpenFound(bool beside)
    {
        if (_finder?.Chosen is not { } row)
            return;
        if (!beside || Split(null))
            _panels!.Active.GoTo(row);
        _finder = null;
    }

    private void ClosePanel()
    {
        _typing = Typing.Nothing;
        if (!_panels!.Close())
            Say($"This is the only panel. {HintOf("app.quit")} ends the program.");
    }

    private void Same(Panel panel)
    {
        if (panel.Row is { Same: { } same } row)
            panel.Go(new Focus.Same(same), $"{row.Name} = {row.Text}");
        else
            Say("No search for this row.");
    }

    private void UsedBy(Panel panel)
    {
        if ((panel.View.ObjectKey ?? (panel.Row?.Opens as Focus.Object)?.Key) is { } key)
            panel.Go(new Focus.UsedBy(key), "Referred to by");
        else
            Say("No object here.");
    }

    private void Open(Panel panel)
    {
        if (panel.Row is not { } row || panel.Open())
            return;
        if (row.Detail is not null || ViewOf(_panels!.ActiveNumber).IsCut)
            _popup = new TextPopup(row.Name, string.Join("\n\n", new[] { row.Text, row.Hint, row.Detail }.Where(t => !string.IsNullOrEmpty(t))));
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

        _copy(json);
        Say("Sent to the clipboard as JSON.");
    }

    private void Find(string? query)
    {
        if (_panels is null)
            Say("Open a capture first: type :open and its path.");
        else if (_finder is not null && query is null)
            _finder = null;
        else
        {
            var hint = $"{HintOf("find.open")} opens, {HintOf("panels.openBeside")} in a new panel, {HintOf("cancel")} closes";
            _workspace.With(capture => _finder = new Finder(capture, query ?? "", hint));
        }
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
            _workspace.TryOpen(path, _workspace.NewWorkFolder());
        }
    }

    private void Say(string text) => _said = text;

    /// <summary>One way to start a command: its first key, or what to type after a colon.</summary>
    private string HintOf(string id) => _keymap.KeysOf(id).FirstOrDefault() ?? ":" + (_settings.Commands.First(c => c.Id == id).Names?[0] ?? id);

    private string HelpText()
    {
        var lines = _settings.Problems.Select(p => $"{p.File}: {p.Text}").ToList();
        foreach (var group in _settings.Commands.Where(c => _commands.ContainsKey(c.Id)).GroupBy(c => c.Group))
        {
            lines.Add("");
            lines.Add(group.Key);
            lines.AddRange(group.Select(c =>
                $"  {string.Join("  ", _keymap.KeysOf(c.Id).Concat((c.Names ?? []).Select(n => ":" + n))),-34} {c.Title}  ({c.Id})"));
        }

        lines.AddRange(["", "Any other text after : finds an object by name or ElementId.",
            "An [ElementId] is worked out from the UniqueId, and can be wrong in a workshared model."]);
        return string.Join('\n', lines).TrimStart('\n');
    }

    // ---- settings ----

    /// <summary>Read the settings again when a file of them changed. A terminal does not say when someone comes back to it.</summary>
    /// <returns>Whether they did.</returns>
    public bool Refresh()
    {
        if (DateTime.UtcNow - _settingsRead < TimeSpan.FromSeconds(1))
            return false;
        _settingsRead = DateTime.UtcNow;
        if (Stamp() == _settingsStamp)
            return false;
        ReadSettings();
        return true;
    }

    private void ReadSettings()
    {
        // First, so that a change during the reading is seen the next time.
        _settingsStamp = Stamp();
        _settingsRead = DateTime.UtcNow;
        _settings = ExplorerSettings.Load(_settingsFolder);
        _keymap = new Keymap(_settings.Keybindings);
        if (_settings.Themes.All(t => t.Name != _theme))
            _theme = null;
        SetLook();
        if (_settings.Problems is [var first, ..])
            Say($"{first.File}: {first.Text}{(_settings.Problems.Count > 1 ? $" {HintOf("help.toggle")} lists all {_settings.Problems.Count} problems." : "")}");
    }

    private void SetLook() => _look = new Look(_settings, _settings.Themes.FirstOrDefault(t => t.Name == _theme) ?? _settings.ThemeFor(_isDark));

    private void UseTheme(string name)
    {
        if (name != "auto" && _settings.Themes.All(t => t.Name != name))
        {
            Say($"The themes are {string.Join(", ", _settings.Themes.Select(t => t.Name))}, and auto.");
            return;
        }

        _theme = name == "auto" ? _settings.Values[_isDark ? "theme.dark" : "theme.light"].GetString() : name;
        SetLook();
    }

    private void EditFile(string file)
    {
        try
        {
            var path = SettingsEditor.Prepare(_settingsFolder!, file);
            Say(SettingsEditor.Show(path) ? $"Opened {path}" : $"No program opens it. The file is {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Say(ex.Message);
        }
    }

    /// <summary>Tells one state of the files from another.</summary>
    private string Stamp()
    {
        try
        {
            var themes = new DirectoryInfo(Path.Combine(_settingsFolder!, ExplorerSettings.ThemesFolder));
            return string.Join('|', new[] { ExplorerSettings.SettingsFile, ExplorerSettings.KeybindingsFile }.Select(f => new FileInfo(Path.Combine(_settingsFolder!, f)))
                .Concat(themes.Exists ? themes.GetFiles("*.json").OrderBy(f => f.Name, StringComparer.Ordinal) : [])
                .Select(f => f.Exists ? $"{f.Name} {f.LastWriteTimeUtc.Ticks} {f.Length}" : ""));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    // ---- drawing ----

    public Canvas Draw(int width, int height)
    {
        var canvas = new Canvas(Math.Max(1, width), Math.Max(1, height), _look.Plain);
        _area = new Area(0, 0, canvas.Width, Math.Max(1, canvas.Height - 1));
        var status = _workspace.Status;
        if (_panels is null && status.State == "open")
            _workspace.With(capture => _panels = new Panels(capture));

        if (_panels is null)
            DrawStart(canvas, status);
        else
        {
            foreach (var (number, area) in _panels.Places(_area))
            {
                var active = number == _panels.ActiveNumber;
                ViewOf(number).Draw(canvas, _look, area, number, active, active && _typing == Typing.Filter ? _text : null);
            }
        }

        DrawStatus(canvas);
        _finder?.Draw(canvas, _look);
        _popup?.Draw(canvas, _look);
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

    private void DrawStart(Canvas canvas, WorkspaceStatus status)
    {
        var (title, text) = status.State switch
        {
            "opening" => ($"Opening {status.Name}", $"Reading and indexing it, {(status.Seconds ?? 0).ToString("0", CultureInfo.InvariantCulture)} s so far. A very large capture can take a minute."),
            "failed" => ($"{status.Name} could not be opened", status.Error ?? ""),
            _ => ("No capture is open", "Type :open and the path of a .project.zip, .project.json or .project.json.gz file.")
        };
        canvas.Write(2, 1, title, _look.Bold, canvas.Width - 1);
        canvas.Write(2, 3, text, status.State == "failed" ? _look.Bad : _look.Plain, canvas.Width - 1);
    }

    private void DrawStatus(Canvas canvas)
    {
        var y = canvas.Height - 1;
        canvas.Fill(0, y, canvas.Width, _look.Status);
        if (_typing == Typing.Command)
        {
            canvas.Write(0, y, $":{_text}█", _look.Status, canvas.Width);
            return;
        }

        var x = 0;
        if (_panels is not null)
        {
            var alone = _panels.IsAlone ? " alone" : "";
            x = canvas.Write(x, y, $" {_workspace.Status.Name} ", _look.StatusProject, canvas.Width / 2);
            x = canvas.Write(x, y, $" {_panels.ActiveNumber}{alone} ", _look.StatusPanel, canvas.Width);
            x = canvas.Write(x, y, _panels.Active.Mode == Mode.Members ? " M " : " P ", _panels.Active.Mode == Mode.Members ? _look.StatusMembers : _look.StatusParameters, canvas.Width);
        }

        var hints = $"{HintOf("find.toggle")} find  {HintOf("mode.next")} mode  {HintOf("help.toggle")} help ";
        if (_said != "")
            canvas.Write(x + 1, y, _said, _look.Status, canvas.Width);
        else if (canvas.Width - hints.Length > x)
            canvas.Write(canvas.Width - hints.Length, y, hints, _look.Status, canvas.Width);
    }
}
