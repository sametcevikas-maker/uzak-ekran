using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class RemoteInputTests
{
    [Fact]
    public void FrameToDesktop_PrimaryMonitor_IsUnchanged()
    {
        Assert.Equal((960, 540), RemoteInput.FrameToDesktop(960, 540, 0, 0, 1920, 1080));
    }

    [Fact]
    public void FrameToDesktop_SecondMonitor_IsOffset()
    {
        Assert.Equal((1920 + 10, 20), RemoteInput.FrameToDesktop(10, 20, 1920, 0, 1920, 1080));
        Assert.Equal((-1920 + 10, 20), RemoteInput.FrameToDesktop(10, 20, -1920, 0, 1920, 1080));
    }

    [Fact]
    public void FrameToDesktop_ClampsToTheFrame()
    {
        Assert.Equal((0, 0), RemoteInput.FrameToDesktop(-5, -5, 0, 0, 1920, 1080));
        Assert.Equal((1919, 1079), RemoteInput.FrameToDesktop(4000, 4000, 0, 0, 1920, 1080));
    }

    [Theory]
    [InlineData(100, -120)]  // one notch down
    [InlineData(-100, 120)]  // one notch up
    [InlineData(300, -360)]
    [InlineData(1, -1)]      // trackpad: still moves
    [InlineData(-1, 1)]
    [InlineData(0, 0)]
    [InlineData(100000, -1200)] // capped
    public void BrowserWheelToWindows(int deltaY, int expected)
    {
        Assert.Equal(expected, RemoteInput.BrowserWheelToWindows(deltaY));
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(640, 360, 960, 540)]
    [InlineData(1279, 719, 1919, 1079)]
    public void VideoToFrameScalesUp(int x, int y, int fx, int fy)
    {
        Assert.Equal((fx, fy), RemoteInput.VideoToFrame(x, y, 1280, 720, 1920, 1080));
    }

    [Fact]
    public void VideoToFrameKeepsUnscaledPositions()
    {
        Assert.Equal((5, 7), RemoteInput.VideoToFrame(5, 7, 1920, 1080, 1920, 1080));
    }
}
