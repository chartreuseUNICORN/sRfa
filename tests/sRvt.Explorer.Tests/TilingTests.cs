using sRvt.Explorer.Browsing;

namespace sRvt.Explorer.Tests;

public sealed class TilingTests
{
    // 1 on the left; on the right 2 above 3.
    private static readonly Tiling Three = new Tiling.One(1).Divide(1, 2, sideBySide: true).Divide(2, 3, sideBySide: false);

    [Fact]
    public void Panels_fill_the_area_without_a_gap_also_when_it_is_odd()
    {
        var places = Three.Places(new Area(0, 0, 81, 25));

        places[1].Should().Be(new Area(0, 0, 40, 25));
        places[2].Should().Be(new Area(40, 0, 41, 12));
        places[3].Should().Be(new Area(40, 12, 41, 13));
    }

    [Theory]
    [InlineData(1, Side.Right, 3)] // of two, the one that was active last
    [InlineData(1, Side.Left, null)]
    [InlineData(2, Side.Down, 3)]
    [InlineData(3, Side.Left, 1)]
    internal void The_panel_beside_another_is(int from, Side side, int? expected) => Three.Beside(from, side, [3, 2, 1]).Should().Be(expected);

    [Fact]
    public void What_a_closed_panel_was_split_from_gets_its_place()
    {
        Three.Without(1).Should().Be(new Tiling.Split(false, 0.5, new Tiling.One(2), new Tiling.One(3)));
        new Tiling.One(1).Without(1).Should().BeNull();
    }

    [Fact]
    public void A_panel_grows_in_its_own_split_and_never_takes_all_of_it()
    {
        Three.Grow(3, 0.1).Places(new Area(0, 0, 100, 100))[3].Height.Should().Be(60);
        Three.Grow(3, 5).Places(new Area(0, 0, 100, 100))[2].Height.Should().Be(10);
    }

    [Fact]
    public void Panels_that_swap_change_places() =>
        Three.Swap(1, 3).Places(new Area(0, 0, 100, 100))[3].Should().Be(Three.Places(new Area(0, 0, 100, 100))[1]);
}
