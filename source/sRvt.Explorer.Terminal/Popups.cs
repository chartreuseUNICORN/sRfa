using System.Text;
using sRvt.Explorer.Browsing;

namespace sRvt.Explorer.Terminal;

/// <summary>A text over the panels, such as the help or a value that did not fit its row.</summary>
internal sealed class TextPopup(string title, string text)
{
    private int _top;
    private int _page = 1;

    public void Move(int by) => _top = Math.Max(0, _top + by);

    public void MovePage(int by) => Move(by * _page);

    public void MoveToEnd() => _top = int.MaxValue / 2;

    public void Draw(Canvas canvas, Look look)
    {
        var width = Math.Min(canvas.Width - 4, 92);
        if (width < 8 || canvas.Height < 6)
            return;
        var lines = text.Split('\n').SelectMany(line => Wrap(line, width - 4)).ToList();
        var height = Math.Min(lines.Count + 2, canvas.Height - 3);
        _page = height - 2;
        _top = Math.Clamp(_top, 0, Math.Max(0, lines.Count - _page));
        var area = new Area((canvas.Width - width) / 2, (canvas.Height - 1 - height) / 2, width, height);
        Frame(canvas, look, area, title, lines.Count > _page ? "more below, Esc closes" : "Esc closes");
        for (var i = 0; i < _page && _top + i < lines.Count; i++)
            canvas.Write(area.X + 2, area.Y + 1 + i, lines[_top + i], look.Plain, area.Right - 2);
    }

    public static void Frame(Canvas canvas, Look look, Area area, string title, string hint)
    {
        canvas.Clear(area);
        var (right, bottom) = (area.Right - 1, area.Bottom - 1);
        for (var y = area.Y; y <= bottom; y++)
        {
            var (start, end) = y == area.Y ? ("╭", "╮") : y == bottom ? ("╰", "╯") : ("│", "│");
            if (y == area.Y || y == bottom)
                canvas.Fill(area.X, y, right, look.ActiveFrame, "─");
            canvas.Write(area.X, y, start, look.ActiveFrame, area.Right);
            canvas.Write(right, y, end, look.ActiveFrame, area.Right);
        }

        canvas.Write(area.X + 2, area.Y, $" {title} ", look.ActivePath, right - 1);
        canvas.Write(area.X + 2, bottom, $" {hint} ", look.Frame, right - 1);
    }

    private static IEnumerable<string> Wrap(string line, int width)
    {
        var part = new StringBuilder();
        var used = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            var size = Canvas.WidthOf(rune.ToString());
            if (used + size > width)
            {
                yield return part.ToString();
                part.Clear();
                used = 0;
            }

            part.Append(rune);
            used += size;
        }

        yield return part.ToString();
    }
}

/// <summary>Finds an object by name or ElementId as someone types.</summary>
internal sealed class Finder
{
    private const int MostRows = 300;

    private readonly OpenCapture _capture;
    private readonly string _hint;

    /// <summary>A class, or an object of the class above it.</summary>
    private List<(string? Class, ObjectRow? Row)> _lines = [];

    private int _total;
    private int _cursor;
    private int _top;

    /// <param name="hint">What the keys do.</param>
    public Finder(OpenCapture capture, string query, string hint)
    {
        (_capture, Query, _hint) = (capture, query, hint);
        Search();
    }

    public string Query { get; private set; }

    public ObjectRow? Chosen => _cursor < _lines.Count ? _lines[_cursor].Row : null;

    public void Type(string query)
    {
        Query = query;
        Search();
    }

    /// <summary>About a page further, to the nearest object.</summary>
    public void MoveFar(int by)
    {
        for (var i = 0; i < Math.Abs(by); i++)
            Move(Math.Sign(by));
    }

    /// <summary>To the next object in a direction, past the names of classes.</summary>
    public void Move(int by)
    {
        for (var i = _cursor + by; i >= 0 && i < _lines.Count; i += by)
        {
            if (_lines[i].Row is null)
                continue;
            _cursor = i;
            return;
        }
    }

    public void Draw(Canvas canvas, Look look)
    {
        var width = Math.Min(canvas.Width - 4, 92);
        var height = Math.Min(canvas.Height - 3, 30);
        if (width < 20 || height < 6)
            return;
        var area = new Area((canvas.Width - width) / 2, 1, width, height);
        TextPopup.Frame(canvas, look, area, "Find", _hint);
        canvas.Write(area.X + 2, area.Y + 1, $"› {Query}█", look.Bold, area.Right - 2);
        canvas.Write(area.X + 2, area.Y + 2, _total == 0 ? "Nothing matches." : _total == 1 ? "1 object" : $"{_total:N0} objects{(_total > MostRows ? $", the best {MostRows} shown" : "")}", look.Soft, area.Right - 2);

        var (y, room) = (area.Y + 3, height - 4);
        // The line before the cursor can be its class.
        _top = Math.Clamp(_top, Math.Max(0, _cursor - room + 1), Math.Max(0, _cursor - 1));
        for (var i = 0; i < room && _top + i < _lines.Count; i++)
        {
            var (name, row) = _lines[_top + i];
            if (row is null)
            {
                canvas.Write(area.X + 2, y + i, name!, look.Soft, area.Right - 2);
                continue;
            }

            var chosen = _top + i == _cursor;
            var style = chosen ? look.Cursor : look.Plain;
            canvas.Fill(area.X + 1, y + i, area.Right - 1, style);
            var x = canvas.Write(area.X + 4, y + i, CaptureViews.LabelOf(row), style, area.Right - 2);
            if (row.Stub)
                canvas.Write(x + 2, y + i, "stub", look.Soft with { Back = style.Back }, area.Right - 2);
        }
    }

    private void Search()
    {
        var found = _capture.Search(Query, stubs: true, MostRows);
        _total = found.Total;
        _lines = found.Groups.Where(g => g.Rows.Count > 0)
            .SelectMany(g => g.Rows.Select(r => ((string?)null, (ObjectRow?)r)).Prepend(($"{CaptureViews.ShortClass(g.Class)}  {g.Total:N0}", null))).ToList();
        _cursor = _lines.Count > 1 ? 1 : 0;
        _top = 0;
    }
}
