using System.Globalization;
using sRvt.Explorer.Browsing;

namespace sRvt.Explorer.Terminal;

/// <summary>Draws a panel in its frame, and keeps how far it is scrolled.</summary>
internal sealed class PanelView(Panel panel)
{
    /// <summary>What each line below the head is: a row, or the bar above the row with <c>~line</c>.</summary>
    private readonly List<int> _lines = [];

    private readonly List<int> _lineOf = [];
    private int _version = -1;
    private int _nameWidth;
    private int _top;

    public Panel Panel => panel;

    /// <summary>How many lines of rows fitted the last time.</summary>
    public int Height { get; private set; } = 1;

    /// <summary>Whether the value of the row under the cursor was cut the last time.</summary>
    public bool IsCut { get; private set; }

    /// <param name="typing">What is typed in the filter, when the keys go there.</param>
    public void Draw(Canvas canvas, Area area, int number, bool active, string? typing)
    {
        canvas.Clear(area);
        if (area.Width < 8 || area.Height < 4)
            return;
        Measure();
        DrawFrame(canvas, area, number, active, typing);

        var (left, right, y, bottom) = (area.X + 2, area.Right - 2, area.Y + 1, area.Bottom - 1);
        // In a low panel the rows are worth more than what is above them.
        if (area.Height >= 8)
        {
            foreach (var (text, style) in new[] { (panel.View.Subtitle, Theme.Soft), (panel.View.Note, Theme.Note) })
            {
                if (!string.IsNullOrEmpty(text))
                    canvas.Write(left, y++, text, style, right);
            }
        }

        Height = Math.Max(1, bottom - y);
        if (panel.Rows.Count == 0)
        {
            canvas.Write(left, y, panel.View.Rows.Count > 0 ? "No row matches. Esc clears the filter." : panel.View.Empty, Theme.Soft, right);
            return;
        }

        Scroll();
        for (var i = 0; i < Height && _top + i < _lines.Count; i++)
        {
            var line = _lines[_top + i];
            // The bar of the first row stays in sight. The cursor is never on this line, but for the very first row.
            var bar = line < 0 ? ~line : i == 0 && _top > 0 && panel.Rows[line].Section is not null ? line : -1;
            if (bar >= 0)
            {
                canvas.Fill(area.X + 1, y + i, area.Right - 1, Theme.Section);
                canvas.Write(left, y + i, panel.Rows[bar].Section!, Theme.Section, right);
            }
            else
                DrawRow(canvas, area, y + i, panel.Rows[line], line == panel.Cursor, active);
        }
    }

    private void DrawFrame(Canvas canvas, Area area, int number, bool active, string? typing)
    {
        var frame = active ? Theme.ActiveFrame : Theme.Frame;
        var (left, right, bottom) = (area.X, area.Right - 1, area.Bottom - 1);
        canvas.Fill(left, area.Y, right, frame, "─");
        canvas.Fill(left, bottom, right, frame, "─");
        for (var y = area.Y + 1; y < bottom; y++)
        {
            canvas.Write(left, y, "│", frame, area.Right);
            canvas.Write(right, y, "│", frame, area.Right);
        }

        canvas.Write(left, area.Y, "╭", frame, area.Right);
        canvas.Write(right, area.Y, "╮", frame, area.Right);
        canvas.Write(left, bottom, "╰", frame, area.Right);
        canvas.Write(right, bottom, "╯", frame, area.Right);

        // The end of the path says where this is, so the start goes first when there is no room.
        var room = area.Width - 8;
        var first = panel.Path.Count - 1;
        for (var width = Canvas.WidthOf(panel.Path[first].Label); first > 0; first--)
        {
            width += Canvas.WidthOf(panel.Path[first - 1].Label) + 3;
            if (width > room)
                break;
        }

        var x = canvas.Write(left + 2, area.Y, $" {number} ", active ? Theme.StatusPanel : frame, right);
        if (first > 0)
            x = canvas.Write(x, area.Y, " …", frame, right);
        for (var i = first; i < panel.Path.Count; i++)
        {
            var last = i == panel.Path.Count - 1;
            x = canvas.Write(x, area.Y, i > first || first > 0 ? " ›" : "", frame, right);
            x = canvas.Write(x, area.Y, $" {panel.Path[i].Label} ", last && active ? Theme.ActivePath : frame, right);
            if (!last)
                x--;
        }

        var position = $" {Number(panel.Rows.Count == 0 ? 0 : panel.Cursor + 1)}/{Number(panel.Rows.Count)}{(panel.Rows.Count < panel.View.Rows.Count ? $" of {Number(panel.View.Rows.Count)}" : "")} ";
        var start = right - 1 - position.Length;
        if (start > left + 2)
            canvas.Write(start, bottom, position, frame, right);
        if (typing is not null || panel.Current.Filter != "")
            canvas.Write(left + 2, bottom, $" /{typing ?? panel.Current.Filter}{(typing is null ? " " : "█ ")}", typing is null ? Theme.Note : Theme.ActivePath, start);
    }

    private void DrawRow(Canvas canvas, Area area, int y, Row row, bool cursor, bool active)
    {
        var (left, right) = (area.X + 2, area.Right - 2);
        var on = cursor ? active ? Theme.Cursor : Theme.OtherCursor : (Style?)null;
        if (on is { } back)
            canvas.Fill(area.X + 1, y, area.Right - 1, back);
        var names = Math.Min(_nameWidth, (right - left) / 2);

        var style = row.Opens is not null ? Theme.Opens : row.Tone == RowTone.Quiet ? Theme.Soft : Theme.Plain;
        canvas.Write(left + row.Depth * 2, y, row.Name, On(style), left + names);
        var x = canvas.Write(left + names + 2, y, row.Text, On(row.Tone switch { RowTone.Quiet => Theme.Soft, RowTone.NotCaptured => Theme.Note, _ => style }), right);
        if (row.Hint is { Length: > 0 } hint && x + 4 < right)
            x = canvas.Write(x + 2, y, hint, On(Theme.Soft), right);
        if (cursor)
            IsCut = x >= right || Canvas.WidthOf(row.Name) + row.Depth * 2 > names;

        // On the bar of the cursor every text has its color, or some could not be read.
        Style On(Style plain) => on is { } bar ? bar with { Bold = plain.Bold } : plain;
    }

    private void Measure()
    {
        if (_version == panel.Version)
            return;
        _version = panel.Version;
        _lines.Clear();
        _lineOf.Clear();
        for (var i = 0; i < panel.Rows.Count; i++)
        {
            var section = panel.Rows[i].Section;
            if (section is not null && (i == 0 || panel.Rows[i - 1].Section != section))
                _lines.Add(~i);
            _lineOf.Add(_lines.Count);
            _lines.Add(i);
        }

        _nameWidth = Math.Clamp(panel.Rows.Select(r => Canvas.WidthOf(r.Name) + r.Depth * 2).DefaultIfEmpty().Max(), 8, 48);
        _top = 0;
    }

    private void Scroll()
    {
        var line = _lineOf[panel.Cursor];
        // The line before it stays in sight too: it can be its bar.
        _top = Math.Min(_top, Math.Max(0, line - 1));
        _top = Math.Max(_top, line - Height + 1);
        _top = Math.Clamp(_top, 0, Math.Max(0, _lines.Count - Height));
    }

    private static string Number(int number) => number.ToString("N0", CultureInfo.InvariantCulture);
}
