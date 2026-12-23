using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using sRvt.Explorer.Browsing;

namespace sRvt.Explorer.Terminal;

/// <param name="Red">0 to 255, as the others.</param>
internal readonly record struct Color(byte Red, byte Green, byte Blue);

/// <param name="Text">Null for that of the terminal.</param>
/// <param name="Back">Null for that of the terminal.</param>
internal readonly record struct Style(Color? Text = null, Color? Back = null, bool Bold = false, bool Italic = false, bool Underline = false);

/// <summary>A part of a text with a style of its own.</summary>
internal readonly record struct Mark(int Start, int End, Style Style);

/// <summary>The theme and emphasis of the user as styles of a terminal. Nothing else makes a color.</summary>
internal sealed class Look
{
    private readonly Theme _theme;
    private readonly Regex? _keywords;
    private readonly Dictionary<string, Emphasis> _keywordStyles = new(StringComparer.OrdinalIgnoreCase);

    public Look(ExplorerSettings settings, Theme theme)
    {
        _theme = theme;
        var own = settings.Values["terminal.background"].GetString() == "terminal";
        Plain = own ? new Style() : new Style(Of("text"), Of("panel"));
        Bold = Plain with { Bold = true };
        Soft = Plain with { Text = Of("soft") };
        Note = Plain with { Text = Of("note") };
        Bad = Plain with { Text = Of("bad") };
        Frame = Soft;
        ActiveFrame = Plain with { Text = Of("panel.active"), Bold = true };
        ActivePath = On("panel.path");
        ActiveNumber = On("panel.number");
        Section = new Style(Of("on-dark"), Of("shade2"), Bold: true);
        // The colors of the text are made for this background, also when the one around it is that of the terminal.
        Cursor = new Style(Of("text"), Of("chosen"));
        OtherCursor = new Style(Of("text"), Of("hover"));
        Found = new Style(Of("on-found"), Of("found"));
        Status = new Style(Of("text"), Of("bg"));
        StatusProject = On("status.project");
        StatusPanel = On("status.panel");
        StatusMembers = On("status.members");
        StatusParameters = On("status.parameters");

        foreach (var entry in settings.Values["highlight.keywords"].EnumerateArray())
        {
            foreach (var word in entry.GetProperty("words").EnumerateArray().Select(w => w.GetString()).Where(w => !string.IsNullOrEmpty(w)))
                _keywordStyles[word!] = new Emphasis(TextOf(entry, "color"), TextOf(entry, "style"));
        }

        // Whole words. The longer ones first, so that they are not cut.
        if (_keywordStyles.Count > 0)
        {
            var words = _keywordStyles.Keys.OrderByDescending(w => w.Length).Select(Regex.Escape);
            _keywords = new Regex($@"(?<![\p{{L}}\p{{N}}_])(?:{string.Join('|', words)})(?![\p{{L}}\p{{N}}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        // The text of those is made to be read on them.
        Style On(string id) => new(Of("status.text"), Of(id), Bold: true);
        static string? TextOf(JsonElement entry, string name) => entry.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    public Style Plain { get; }

    public Style Bold { get; }

    public Style Soft { get; }

    /// <summary>What the capture does not have, and why.</summary>
    public Style Note { get; }

    public Style Bad { get; }

    public Style Frame { get; }

    public Style ActiveFrame { get; }

    public Style ActivePath { get; }

    public Style ActiveNumber { get; }

    public Style Section { get; }

    public Style Cursor { get; }

    /// <summary>The row under the cursor of a panel that is not active.</summary>
    public Style OtherCursor { get; }

    /// <summary>The matches of a jump.</summary>
    public Style Found { get; }

    public Style Status { get; }

    public Style StatusProject { get; }

    public Style StatusPanel { get; }

    public Style StatusMembers { get; }

    public Style StatusParameters { get; }

    /// <summary>Whether the theme for <c>auto</c> is the dark one. A terminal does not say what it looks like.</summary>
    public static bool IsDark()
    {
        if (OperatingSystem.IsWindows())
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is 0;
        // Some terminals name their colors, the background last: 7 and 15 are white.
        return Environment.GetEnvironmentVariable("COLORFGBG")?.Split(';')[^1] is not ("7" or "15");
    }

    /// <summary>The styles of the name and the value of a row: its shape for both, its type or class for the value.</summary>
    public (Style Name, Style Value) Of(Row row)
    {
        if (row.Opens is null && row.Tone != RowTone.Plain)
            return row.Tone == RowTone.Quiet ? (Soft, Soft) : (Plain, Note);

        var shape = row.Opens is null ? "atomic" : "composite";
        var (name, value) = (Plain, Plain);
        foreach (var (id, emphasis) in _theme.Emphasis)
        {
            if (id == shape)
                (name, value) = (With(name, emphasis), With(value, emphasis));
            else if (row.Class is null ? id == row.Kind : id == "class" || id == "class." + row.Class)
                value = With(value, emphasis);
        }

        return (name, value);
    }

    /// <summary>The keywords of the user in a text.</summary>
    public IReadOnlyList<Mark> Keywords(string text, Style style) =>
        _keywords?.Matches(text).Select(m => new Mark(m.Index, m.Index + m.Length, With(style, _keywordStyles[m.Value]))).ToList() ?? [];

    private Style With(Style style, Emphasis emphasis)
    {
        if (emphasis.Color is { } color)
            style = style with { Text = color == "none" ? Plain.Text : Parse(color) };
        return emphasis.Style is { } words
            ? style with { Bold = words.Contains("bold"), Italic = words.Contains("italic"), Underline = words.Contains("underline") } : style;
    }

    private Color Of(string id) => Parse(_theme.Colors[id]);

    /// <summary>Reads #rgb, #rrggbb and #rrggbbaa, of which a terminal cannot show the last part.</summary>
    private static Color Parse(string text)
    {
        var digits = text.Length == 4 ? string.Concat(text.Skip(1).Select(c => new string(c, 2))) : text[1..7];
        var number = uint.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new Color((byte)(number >> 16), (byte)(number >> 8), (byte)number);
    }
}
