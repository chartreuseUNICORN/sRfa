namespace sRvt.Explorer.Browsing;

/// <summary>The panels that tile the screen, one of which is active and gets the keys.</summary>
internal sealed class Panels
{
    public const int Most = 9;

    private readonly OpenCapture _capture;
    private readonly SortedDictionary<int, Panel> _all = [];

    /// <summary>All of them, the latest active first.</summary>
    private readonly List<int> _recent = [1];

    public Panels(OpenCapture capture)
    {
        _capture = capture;
        _all.Add(1, new Panel(capture));
    }

    public IReadOnlyDictionary<int, Panel> All => _all;

    public Tiling Tiling { get; private set; } = new Tiling.One(1);

    public int ActiveNumber => _recent[0];

    public Panel Active => _all[ActiveNumber];

    /// <summary>Whether the active panel covers the others.</summary>
    public bool IsAlone { get; private set; }

    /// <summary>Divide the active panel and go to the new one, which starts as a copy of it. False when there are too many.</summary>
    public bool Split(bool sideBySide)
    {
        if (_all.Count >= Most)
            return false;
        var number = Enumerable.Range(1, Most).First(n => !_all.ContainsKey(n));
        var panel = new Panel(_capture, Active.Path, Active.Mode);
        Tiling = Tiling.Divide(ActiveNumber, number, sideBySide);
        _all.Add(number, panel);
        _recent.Insert(0, number);
        IsAlone = false;
        return true;
    }

    /// <summary>Close the active panel. The one that was active before is active again. False for the only one.</summary>
    public bool Close()
    {
        if (Tiling.Without(ActiveNumber) is not { } left)
            return false;
        Tiling = left;
        _all.Remove(ActiveNumber);
        _recent.RemoveAt(0);
        IsAlone = false;
        return true;
    }

    /// <summary>Close all but the active one.</summary>
    public void Only()
    {
        var active = ActiveNumber;
        foreach (var other in _all.Keys.Where(n => n != active).ToList())
            _all.Remove(other);
        _recent.RemoveAll(n => n != active);
        Tiling = new Tiling.One(active);
        IsAlone = false;
    }

    public void Go(int number)
    {
        if (!_all.ContainsKey(number))
            return;
        _recent.Remove(number);
        _recent.Insert(0, number);
        IsAlone = false;
    }

    public void Go(Side side)
    {
        if (Tiling.Beside(ActiveNumber, side, _recent) is { } beside)
            Go(beside);
    }

    public void Swap(Side side)
    {
        if (Tiling.Beside(ActiveNumber, side, _recent) is not { } beside)
            return;
        Tiling = Tiling.Swap(ActiveNumber, beside);
        IsAlone = false;
    }

    public void Grow(double by)
    {
        Tiling = Tiling.Grow(ActiveNumber, by);
        IsAlone = false;
    }

    public void Alone() => IsAlone = !IsAlone && _all.Count > 1;

    public IReadOnlyDictionary<int, Area> Places(Area area) =>
        IsAlone ? new Dictionary<int, Area> { [ActiveNumber] = area } : Tiling.Places(area);
}
