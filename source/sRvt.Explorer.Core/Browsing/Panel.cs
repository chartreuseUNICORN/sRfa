namespace sRvt.Explorer.Browsing;

/// <summary>A place on the way to what a panel shows.</summary>
internal sealed class Step(Focus focus, string label)
{
    public Focus Focus { get; } = focus;

    public string Label { get; set; } = label;

    public string Filter { get; set; } = "";

    /// <summary>The row that was left, for each mode, as an index in the rows without the filter.</summary>
    public Dictionary<Mode, int> Cursors { get; init; } = [];

    public Step Copy() => new(Focus, Label) { Filter = Filter, Cursors = new Dictionary<Mode, int>(Cursors) };
}

/// <summary>One view of the capture: the path to it, the mode, a filter and a cursor. It draws nothing.</summary>
internal sealed class Panel
{
    private readonly OpenCapture _capture;
    private List<Step> _path;

    public Panel(OpenCapture capture, IEnumerable<Step>? path = null, Mode mode = Mode.Members)
    {
        _capture = capture;
        _path = path?.Select(s => s.Copy()).ToList() ?? [Home()];
        Mode = mode;
        Show();
    }

    public IReadOnlyList<Step> Path => _path;

    public Step Current => _path[^1];

    public Mode Mode { get; private set; }

    public View View { get; private set; } = null!;

    /// <summary>What the filter leaves of the rows.</summary>
    public IReadOnlyList<Row> Rows { get; private set; } = [];

    /// <summary>Goes up when <see cref="Rows"/> changes.</summary>
    public int Version { get; private set; }

    /// <summary>In <see cref="Rows"/>. 0 when there are none.</summary>
    public int Cursor { get; private set; }

    public Row? Row => Cursor < Rows.Count ? Rows[Cursor] : null;

    /// <summary>The pattern of the last jump, which marks its matches. Null when there is none.</summary>
    public RowPattern? Sought { get; private set; }

    /// <summary>For each of <see cref="Rows"/>, where it is without the filter.</summary>
    private List<int> _places = [];

    public void Go(Focus focus, string label)
    {
        if (focus == Current.Focus)
            return;
        _path.Add(new Step(focus, label));
        Show();
    }

    /// <summary>Go to an object from the start, with nothing before it in the path but home.</summary>
    public void GoTo(ObjectRow row)
    {
        _path = [Home(), new Step(new Focus.Object(row.Key), CaptureViews.LabelOf(row))];
        Show();
    }

    /// <summary>Open the row under the cursor. False when it opens nothing.</summary>
    public bool Open()
    {
        if (Row is not { Opens: { } focus } row)
            return false;
        Go(focus, row.Label ?? row.Name);
        return true;
    }

    public bool Back()
    {
        if (_path.Count == 1)
            return false;
        _path.RemoveAt(_path.Count - 1);
        Show();
        return true;
    }

    /// <summary>Back to the start, with nothing left of the path or a filter.</summary>
    public void GoHome()
    {
        _path = [Home()];
        Show();
    }

    public void SetMode(Mode mode)
    {
        Mode = mode;
        Show();
    }

    public void Filter(string text)
    {
        Current.Filter = text;
        Narrow();
    }

    public void Move(int to)
    {
        Cursor = Math.Clamp(to, 0, Math.Max(0, Rows.Count - 1));
        if (Rows.Count > 0)
            Current.Cursors[Mode] = _places[Cursor];
    }

    /// <summary>Go to the first row from a place on that a pattern matches. All rows stay, unlike with the filter.</summary>
    /// <returns>False when there is none; the cursor then stays.</returns>
    public bool Seek(RowPattern pattern, int from)
    {
        Sought = pattern;
        return ToMatch(from, 1);
    }

    /// <summary>Go to the next match of the last pattern, or with -1 to the one before. Past an end it goes on at the other.</summary>
    /// <returns>Which match it is, from 1, and of how many; 0 of 0 when there is none.</returns>
    public (int Number, int Count) NextMatch(int way, int? from = null)
    {
        if (Sought is null || !ToMatch(from ?? Cursor + way, way))
            return (0, 0);
        var all = Enumerable.Range(0, Rows.Count).Where(i => Sought.IsIn(Rows[i])).ToList();
        return (all.IndexOf(Cursor) + 1, all.Count);
    }

    public void StopSeeking() => Sought = null;

    private bool ToMatch(int from, int way)
    {
        for (var step = 0; step < Rows.Count; step++)
        {
            var i = ((from + way * step) % Rows.Count + Rows.Count) % Rows.Count;
            if (!Sought!.IsIn(Rows[i]))
                continue;
            Move(i);
            return true;
        }

        return false;
    }

    /// <summary>Read what is shown again.</summary>
    public void Show()
    {
        try
        {
            View = CaptureViews.Load(_capture, Current.Focus, Mode);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A part of the file that cannot be read must not end the program.
            View = new View { Title = Current.Label, Note = $"This could not be read. {ex.Message}", Empty = "Press r to try again.", Rows = [] };
        }

        Current.Label = View.Label ?? Current.Label;
        Narrow();
    }

    private void Narrow()
    {
        var words = Current.Filter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _places = Enumerable.Range(0, View.Rows.Count).Where(i => words.All(w => Has(View.Rows[i], w))).ToList();
        Rows = _places.Select(i => View.Rows[i]).ToList();
        Version++;
        var wanted = Current.Cursors.GetValueOrDefault(Mode);
        var next = _places.FindIndex(i => i >= wanted);
        // Not saved, so that clearing the filter finds the row again.
        Cursor = next < 0 ? Math.Max(0, Rows.Count - 1) : next;
    }

    private static bool Has(Row row, string word) => new[] { row.Name, row.Text, row.Hint }.Any(t => t?.Contains(word, StringComparison.OrdinalIgnoreCase) == true);

    private static Step Home() => new(new Focus.Home(), "⌂");
}
