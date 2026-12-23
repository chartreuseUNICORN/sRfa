using System.Globalization;
using System.Text;
using sRvt.Explorer.Browsing;

namespace sRvt.Explorer.Terminal;

/// <summary>What one screen shows, cell by cell, before it goes to the terminal.</summary>
/// <remarks>
/// Every text goes through <see cref="Write"/>. A capture can hold any character, and one that a terminal obeys, such as
/// an escape, must never reach it.
/// </remarks>
internal sealed class Canvas
{
    /// <param name="Text">What a reader sees as one character. Empty for the second half of a wide one.</param>
    public readonly record struct Cell(string Text, Style Style);

    private readonly Cell[] _cells;

    /// <param name="plain">The style of what nothing is written on.</param>
    public Canvas(int width, int height, Style plain)
    {
        (Width, Height, Plain) = (width, height, plain);
        _cells = new Cell[width * height];
        Array.Fill(_cells, new Cell(" ", plain));
    }

    public int Width { get; }

    public int Height { get; }

    public Style Plain { get; }

    public Cell this[int x, int y] => _cells[y * Width + x];

    /// <summary>Write a text in one line, cut with an ellipsis where it would go past <paramref name="end"/>.</summary>
    /// <param name="marks">Parts of the text with another style.</param>
    /// <returns>The cell after it.</returns>
    public int Write(int x, int y, string text, Style style, int end, IReadOnlyList<Mark>? marks = null)
    {
        end = Math.Min(end, Width);
        if (y < 0 || y >= Height || x < 0)
            return x;
        var last = x;
        for (var at = 0; at < text.Length;)
        {
            var length = StringInfo.GetNextTextElementLength(text, at);
            var (shown, width) = Safe(text.Substring(at, length));
            at += length;
            if (width == 0)
                continue;
            if (x + width > end)
            {
                if (end > last)
                    Put(Math.Min(x, end - 1), y, "…", style);
                return end;
            }

            var own = marks?.Where(m => m.Start < at && at <= m.End).Select(m => (Style?)m.Style).FirstOrDefault() ?? style;
            Put(x, y, shown, own);
            if (width == 2)
                Put(x + 1, y, "", own);
            x += width;
        }

        return x;
    }

    /// <summary>Give the cells of a line up to <paramref name="end"/> a style, and make them empty.</summary>
    public void Fill(int x, int y, int end, Style style, string text = " ")
    {
        for (; x < end; x++)
            Put(x, y, text, style);
    }

    public void Clear(Area area)
    {
        for (var y = area.Y; y < area.Bottom; y++)
            Fill(area.X, y, area.Right, Plain);
    }

    /// <summary>A line as text, for a test.</summary>
    public string Line(int y) => string.Concat(Enumerable.Range(0, Width).Select(x => this[x, y].Text)).TrimEnd();

    /// <summary>How many cells a text takes.</summary>
    public static int WidthOf(string text)
    {
        var width = 0;
        for (var at = 0; at < text.Length;)
        {
            var length = StringInfo.GetNextTextElementLength(text, at);
            width += Safe(text.Substring(at, length)).Width;
            at += length;
        }

        return width;
    }

    private void Put(int x, int y, string text, Style style)
    {
        if (x < 0 || x >= Width || y < 0 || y >= Height)
            return;
        _cells[y * Width + x] = new Cell(text, style);
    }

    /// <summary>A character as it may be sent to a terminal, and how many cells it takes there.</summary>
    private static (string Text, int Width) Safe(string element)
    {
        if (element.Length == 1 && element[0] is >= ' ' and <= '~')
            return (element, 1);
        if (element is "\n" or "\r\n" or "\r")
            return ("↵", 1);
        if (element == "\t")
            return (" ", 1);
        if (!Rune.TryGetRuneAt(element, 0, out var first))
            return ("\uFFFD", 1);
        switch (Rune.GetUnicodeCategory(first))
        {
            case UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator:
                return ("·", 1);
            // Such as those that turn the direction of the text, which would mix up the columns.
            case UnicodeCategory.Format:
                return ("", 0);
            case UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark:
                return ("\uFFFD", 1);
        }

        // A character that joins others can have a control or format character in it.
        if (element.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) == UnicodeCategory.Control || (Rune.GetUnicodeCategory(r) == UnicodeCategory.Format && r.Value != 0x200D)))
            element = first.ToString();
        return (element, IsWide(first.Value) ? 2 : 1);
    }

    /// <summary>The blocks that terminals draw over two cells: East Asian text and emoji.</summary>
    private static bool IsWide(int rune) => rune is >= 0x1100 and (<= 0x115F or (>= 0x2E80 and <= 0x303E) or (>= 0x3041 and <= 0x33FF)
        or (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xA000 and <= 0xA4CF) or (>= 0xAC00 and <= 0xD7A3) or (>= 0xF900 and <= 0xFAFF)
        or (>= 0xFE30 and <= 0xFE6F) or (>= 0xFF00 and <= 0xFF60) or (>= 0xFFE0 and <= 0xFFE6) or (>= 0x1F300 and <= 0x1F64F) or (>= 0x1F680 and <= 0x1F6FF)
        or (>= 0x1F900 and <= 0x1FAFF) or (>= 0x20000 and <= 0x3FFFD));
}
