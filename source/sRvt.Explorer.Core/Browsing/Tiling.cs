namespace sRvt.Explorer.Browsing;

internal enum Side
{
    Left,
    Right,
    Up,
    Down
}

/// <summary>A part of the screen, in cells.</summary>
internal readonly record struct Area(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;
}

/// <summary>How panels tile the screen: the number of a panel, or a split of two tilings. The rules are those of <c>web/layout.js</c>.</summary>
internal abstract record Tiling
{
    private const double Least = 0.1;

    public sealed record One(int Panel) : Tiling;

    /// <param name="SideBySide">Otherwise one above the other.</param>
    /// <param name="Share">The part of the first.</param>
    public sealed record Split(bool SideBySide, double Share, Tiling First, Tiling Second) : Tiling;

    public IEnumerable<int> Panels => this is Split split ? split.First.Panels.Concat(split.Second.Panels) : [((One)this).Panel];

    /// <summary>Divide the place of a panel in two halves, with the new one after it.</summary>
    public Tiling Divide(int panel, int added, bool sideBySide) => this switch
    {
        One one when one.Panel == panel => new Split(sideBySide, 0.5, one, new One(added)),
        Split split => split with { First = split.First.Divide(panel, added, sideBySide), Second = split.Second.Divide(panel, added, sideBySide) },
        _ => this
    };

    /// <summary>Take a panel away; what it was split from gets its place. Null when it was the only one.</summary>
    public Tiling? Without(int panel)
    {
        if (this is not Split split)
            return ((One)this).Panel == panel ? null : this;
        var (first, second) = (split.First.Without(panel), split.Second.Without(panel));
        return first is null ? second : second is null ? first : split with { First = first, Second = second };
    }

    /// <summary>Two panels change places.</summary>
    public Tiling Swap(int a, int b) => this switch
    {
        One one => new One(one.Panel == a ? b : one.Panel == b ? a : one.Panel),
        Split split => split with { First = split.First.Swap(a, b), Second = split.Second.Swap(a, b) },
        _ => this
    };

    /// <summary>Give a panel more or, below 0, less of the split that it is directly in.</summary>
    public Tiling Grow(int panel, double by)
    {
        if (this is not Split split)
            return this;
        var isFirst = split.First is One first && first.Panel == panel;
        if (isFirst || (split.Second is One second && second.Panel == panel))
            return split with { Share = Math.Clamp(split.Share + (isFirst ? by : -by), Least, 1 - Least) };
        return split with { First = split.First.Grow(panel, by), Second = split.Second.Grow(panel, by) };
    }

    /// <summary>The place of each panel. Together they fill the area without a gap.</summary>
    public IReadOnlyDictionary<int, Area> Places(Area area)
    {
        var places = new Dictionary<int, Area>();
        Place(this, area);
        return places;

        void Place(Tiling tiling, Area at)
        {
            if (tiling is not Split split)
            {
                places.Add(((One)tiling).Panel, at);
                return;
            }

            var first = (int)Math.Round((split.SideBySide ? at.Width : at.Height) * split.Share);
            Place(split.First, split.SideBySide ? at with { Width = first } : at with { Height = first });
            Place(split.Second, split.SideBySide ? at with { X = at.X + first, Width = at.Width - first } : at with { Y = at.Y + first, Height = at.Height - first });
        }
    }

    /// <summary>The panel beside another. Null at the edge.</summary>
    /// <param name="recent">Of several, the first in this is chosen.</param>
    public int? Beside(int panel, Side side, IEnumerable<int> recent)
    {
        // Large enough that the smallest share is still many cells.
        var places = Places(new Area(0, 0, 1 << 20, 1 << 20));
        var own = places[panel];
        var found = places.Where(p => p.Key != panel && side switch
        {
            Side.Left => p.Value.Right == own.X && Rows(p.Value),
            Side.Right => p.Value.X == own.Right && Rows(p.Value),
            Side.Up => p.Value.Bottom == own.Y && Columns(p.Value),
            _ => p.Value.Y == own.Bottom && Columns(p.Value)
        }).Select(p => p.Key).ToList();
        return recent.Where(found.Contains).Concat(found).Select(p => (int?)p).FirstOrDefault();

        bool Rows(Area other) => Math.Min(own.Bottom, other.Bottom) > Math.Max(own.Y, other.Y);
        bool Columns(Area other) => Math.Min(own.Right, other.Right) > Math.Max(own.X, other.X);
    }
}
