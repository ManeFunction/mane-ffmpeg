using Avalonia;
using ManeFfmpeg.UI.Services;

namespace ManeFfmpeg.UI.Tests;

public class WindowPlacementTests
{
    private static readonly PixelRect Screen = new(0, 25, 1920, 1055);

    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(0, 25, true)]
    [InlineData(-900, 200, true)] // 100 px still show on the left
    [InlineData(1900, 200, false)]
    [InlineData(2500, 100, false)] // on a second monitor that's gone
    [InlineData(100, -1000, false)]
    [InlineData(100, 1075, false)]
    public void A_window_is_reachable_by_its_title_bar(int x, int y, bool reachable) =>
        Assert.Equal(reachable, WindowPlacement.IsReachable(new PixelPoint(x, y), 1000, Screen));

    [Fact]
    public void Centers_with_the_title_bar_on_screen()
    {
        Assert.Equal(new PixelPoint(460, 252), WindowPlacement.Center(new PixelSize(1000, 600), Screen));
        Assert.Equal(new PixelPoint(0, 25), WindowPlacement.Center(new PixelSize(3000, 2000), Screen));
    }
}
