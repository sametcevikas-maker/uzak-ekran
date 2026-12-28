using System.Text.Json;
using Xunit;

namespace UzakEkran.Agent.Synergy.Tests;

public class ScreenMapTests
{
    private static readonly ScreenMap Single = new([new(0, 0, 1920, 1080, true)]);
    // A taller monitor on the left of the primary one, whose top is higher.
    private static readonly ScreenMap Double = new([new(0, 0, 1920, 1080, true), new(-1440, -400, 1440, 2560)]);

    [Theory]
    [InlineData(1925, 500, Side.Right, 6)]
    [InlineData(-1, 500, Side.Left, 1)]
    [InlineData(960, -30, Side.Top, 30)]
    [InlineData(960, 1080, Side.Bottom, 1)]
    public void A_mouse_leaves_over_the_side_it_is_pushed_against(int x, int y, Side side, int by)
    {
        var leaves = Single.LeavesOver(x, y);
        Assert.Equal((side, by), (leaves!.Value.Side, leaves.Value.By));
    }

    [Theory]
    [InlineData(1919, 1079)] // on the screen
    [InlineData(1930, 10)] // the corner with the close button
    [InlineData(1930, 1070)]
    [InlineData(5, -10)]
    public void Not_from_the_screen_or_its_corners(int x, int y) => Assert.Null(Single.LeavesOver(x, y));

    [Fact]
    public void Only_the_outermost_edge_leads_out()
    {
        Assert.Null(Double.LeavesOver(-5, 500)); // the other monitor is there
        Assert.Null(Double.LeavesOver(960, -20)); // that monitor reaches higher
        Assert.Equal(Side.Left, Double.LeavesOver(-1450, 500)!.Value.Side);
        Assert.Equal(Side.Top, Double.LeavesOver(-700, -410)!.Value.Side);
    }

    [Fact]
    public void The_place_along_the_edge_is_kept_as_a_share_of_it()
    {
        var along = Single.LeavesOver(1930, 540)!.Value.Along;
        Assert.Equal(0.5, along, 2);
        Assert.Equal((0, 720), new ScreenMap([new(0, 0, 2560, 1440, true)]).Enter(Side.Left, along));
        Assert.Equal((1919, 540), Single.Enter(Side.Right, along));
        Assert.Equal((960, 1079), Single.Enter(Side.Bottom, 0.5));
    }

    [Fact]
    public void A_mouse_never_enters_between_two_monitors()
    {
        var gap = new ScreenMap([new(0, 0, 1000, 500, true), new(0, 1500, 1000, 500)]);
        var (x, y) = gap.Enter(Side.Left, 0.45);
        Assert.True(gap.Contains(x, y));
    }

    [Fact]
    public void Clamps_to_the_closest_monitor()
    {
        Assert.Equal((1919, 1079), Double.Clamp(5000, 5000));
        Assert.Equal((-1440, 2159), Double.Clamp(-1500, 3000));
        Assert.Equal((960, 540), Double.Center);
    }

    [Fact]
    public void Reads_the_desk_that_the_control_plane_sends()
    {
        using var json = JsonDocument.Parse("""
            {"self":"a","computers":[
              {"id":"a","name":"PC-A","online":true,"left":"","right":"b","up":"","down":""},
              {"id":"b","name":"PC-B","online":false,"left":"a","right":"","up":"","down":""}]}
            """);
        var desk = KvmDesk.Parse(json.RootElement);
        Assert.Equal("a", desk.Self);
        Assert.Equal("PC-B", desk.Beside("a", Side.Right)!.Name);
        Assert.Null(desk.Beside("a", Side.Left));
        Assert.Equal("a", desk.Beside("b", Side.Left)!.Id);
        Assert.False(Assert.Single(desk.Others).Online);

        using var none = JsonDocument.Parse("""{"self":"a","computers":[]}""");
        Assert.Empty(KvmDesk.Parse(none.RootElement).Others);
    }
}
