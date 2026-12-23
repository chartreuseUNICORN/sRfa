namespace sRvt.Explorer.Terminal;

/// <summary>What a key can do outside a text field.</summary>
internal enum Command
{
    Down, Up, HalfPageDown, HalfPageUp, First, Last,
    Open, OpenBeside, Back, Home, NextMode, Same, UsedBy, Copy, Reload, Filter, Cancel,
    GoLeft, GoDown, GoUp, GoRight, SwapLeft, SwapDown, SwapUp, SwapRight,
    SplitBeside, SplitBelow, Grow, Shrink, Alone, Only, ClosePanel,
    CommandLine, Find, Help, Quit
}

/// <summary>Which keys do what. The only place that names them.</summary>
/// <remarks>
/// Those of the desktop, and a second key for each that many terminals cannot send: they give Ctrl+h, Ctrl+j and
/// Ctrl+Enter as Backspace, a new line and Enter.
/// </remarks>
internal static class Keys
{
    public static IReadOnlyList<(Command Command, string Keys, string Text)> All { get; } =
    [
        (Command.Down, "j down", "move down"), (Command.Up, "k up", "move up"),
        (Command.HalfPageDown, "ctrl+d pagedown", "half a page down"), (Command.HalfPageUp, "ctrl+u pageup", "half a page up"),
        (Command.First, "gg home", "first row"), (Command.Last, "G end", "last row"),
        (Command.Open, "enter l right", "open what is bold"), (Command.OpenBeside, "ctrl+enter o", "open it in a new panel"),
        (Command.Back, "h left backspace", "one step back"), (Command.Home, "gh", "home"),
        (Command.Filter, "/", "narrow the rows; Enter keeps it, Esc clears it"), (Command.NextMode, "m", "members or parameters"),
        (Command.Same, "s", "objects with the same value"), (Command.UsedBy, "u", "what refers to this object"),
        (Command.Copy, "y", "copy as JSON"), (Command.Reload, "r", "read again"), (Command.Cancel, "esc", "clear the filter"),
        (Command.GoLeft, "ctrl+h ctrl+left alt+h", "panel on the left"), (Command.GoDown, "ctrl+j ctrl+down alt+j", "panel below"),
        (Command.GoUp, "ctrl+k ctrl+up alt+k", "panel above"), (Command.GoRight, "ctrl+l ctrl+right alt+l", "panel on the right"),
        (Command.SwapLeft, "ctrl+shift+h alt+H", "change places with it"), (Command.SwapDown, "ctrl+shift+j alt+J", ""),
        (Command.SwapUp, "ctrl+shift+k alt+K", ""), (Command.SwapRight, "ctrl+shift+l alt+L", ""),
        (Command.SplitBeside, "|", "split side by side (:vs)"), (Command.SplitBelow, "_", "split one above the other (:sp)"),
        (Command.Grow, "> ctrl+.", "make the panel larger"), (Command.Shrink, "< ctrl+,", "make it smaller"),
        (Command.Alone, "z ctrl+shift+enter", "show the panel alone, and all again"), (Command.Only, "", "close the other panels (:only)"),
        (Command.ClosePanel, "ctrl+w", "close the panel (:q)"),
        (Command.CommandLine, ":", "a command, an ElementId or a name"), (Command.Find, "f ctrl+p", "find an object (:?)"),
        (Command.Help, "?", "this help"), (Command.Quit, "ctrl+q ctrl+c", "end the program (:qa)")
    ];

    private static readonly Dictionary<string, Command> ByKey =
        All.SelectMany(b => b.Keys.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(k => (k, b.Command))).ToDictionary(k => k.k, k => k.Command, StringComparer.Ordinal);

    /// <summary>What a key or two in a row do. Null for nothing.</summary>
    public static Command? Find(string keys) => ByKey.TryGetValue(keys, out var command) ? command : null;

    /// <summary>Whether a longer row of keys starts with this one.</summary>
    public static bool IsStart(string key) => key.Length == 1 && ByKey.Keys.Any(k => k.Length == 2 && k[0] == key[0]);

    /// <summary>A key as <see cref="All"/> writes it: letters as they are typed, others by name, with <c>ctrl+</c>, <c>alt+</c> and <c>shift+</c> before.</summary>
    public static string Name(ConsoleKeyInfo key)
    {
        var (ctrl, alt, shift) = (key.Modifiers.HasFlag(ConsoleModifiers.Control), key.Modifiers.HasFlag(ConsoleModifiers.Alt), key.Modifiers.HasFlag(ConsoleModifiers.Shift));
        var printed = key.KeyChar > ' ' && key.KeyChar != '\u007f';
        // Ctrl and Alt together type a letter on many keyboards.
        if (printed && ctrl == alt)
            return key.KeyChar.ToString();
        if (printed && alt)
            return "alt+" + key.KeyChar;

        var name = key.Key switch
        {
            ConsoleKey.Enter => "enter", ConsoleKey.Escape => "esc", ConsoleKey.Backspace => "backspace", ConsoleKey.Tab => "tab", ConsoleKey.Spacebar => "space",
            ConsoleKey.UpArrow => "up", ConsoleKey.DownArrow => "down", ConsoleKey.LeftArrow => "left", ConsoleKey.RightArrow => "right",
            ConsoleKey.PageUp => "pageup", ConsoleKey.PageDown => "pagedown", ConsoleKey.Home => "home", ConsoleKey.End => "end",
            >= ConsoleKey.A and <= ConsoleKey.Z => ((char)('a' + (key.Key - ConsoleKey.A))).ToString(),
            >= ConsoleKey.D0 and <= ConsoleKey.D9 => ((char)('0' + (key.Key - ConsoleKey.D0))).ToString(),
            ConsoleKey.OemPeriod => ".", ConsoleKey.OemComma => ",",
            _ => key.Key.ToString().ToLowerInvariant()
        };
        // A terminal that sends Ctrl+h as the old Backspace: the key was one of the two, and going back is the harmless one.
        if (name == "backspace")
            return name;
        return (ctrl ? "ctrl+" : "") + (alt ? "alt+" : "") + (shift ? "shift+" : "") + name;
    }
}
