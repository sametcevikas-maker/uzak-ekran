using System.Linq;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Input;
using Xunit;

namespace UzakEkran.Agent.Input.Tests;

public class InputMappingTests
{
    // Windows maps a normalized coordinate n back to the pixel n * size / 65536.
    private static int Back(int normalized, int size) => (int)((long)normalized * size / 65536);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(960, 540)]
    [InlineData(1919, 1079)]
    public void NormalizeAbsolute_SingleMonitor_LandsOnTheSamePixel(int x, int y)
    {
        var (nx, ny) = InputMapping.NormalizeAbsolute(x, y, 0, 0, 1920, 1080);

        Assert.InRange(nx, 0, InputMapping.NormalizedMax);
        Assert.InRange(ny, 0, InputMapping.NormalizedMax);
        Assert.Equal(x, Back(nx, 1920));
        Assert.Equal(y, Back(ny, 1080));
    }

    [Fact]
    public void NormalizeAbsolute_IsNotPixels()
    {
        // Regression: the panel's pixel position was passed to SendInput unchanged, so the
        // cursor stayed in the top-left 1920/65536 of the screen.
        var (nx, ny) = InputMapping.NormalizeAbsolute(1919, 1079, 0, 0, 1920, 1080);

        Assert.True(nx > 65000, $"x = {nx}");
        Assert.True(ny > 65000, $"y = {ny}");
    }

    [Fact]
    public void NormalizeAbsolute_MonitorLeftOfPrimary()
    {
        // Virtual desktop: a 1920 monitor at -1920 and the primary 1920 at 0.
        var (left, _) = InputMapping.NormalizeAbsolute(-1920, 0, -1920, 0, 3840, 1080);
        var (primaryOrigin, _) = InputMapping.NormalizeAbsolute(0, 0, -1920, 0, 3840, 1080);

        Assert.Equal(0, left);
        Assert.Equal(1920, Back(primaryOrigin, 3840)); // offset from the virtual desktop's left edge
    }

    [Fact]
    public void NormalizeAbsolute_ClampsOutsideTheDesktop()
    {
        Assert.Equal((0, 0), InputMapping.NormalizeAbsolute(-50, -50, 0, 0, 1920, 1080));
        var (nx, ny) = InputMapping.NormalizeAbsolute(5000, 5000, 0, 0, 1920, 1080);
        Assert.Equal(1919, Back(nx, 1920));
        Assert.Equal(1079, Back(ny, 1080));
    }

    [Fact]
    public void NormalizeAbsolute_EmptyDesktop_ReturnsZero()
    {
        Assert.Equal((0, 0), InputMapping.NormalizeAbsolute(10, 10, 0, 0, 0, 0));
    }

    [Theory]
    [InlineData(0x25)] // left arrow
    [InlineData(0x28)] // down arrow
    [InlineData(0x2E)] // Delete
    [InlineData(0x24)] // Home
    [InlineData(0x21)] // Page Up
    [InlineData(0x6F)] // keypad divide
    [InlineData(0xA5)] // right Alt (AltGr)
    public void IsExtendedKey_True(ushort vk) => Assert.True(InputMapping.IsExtendedKey(vk));

    [Theory]
    [InlineData(0x41)] // A
    [InlineData(0x0D)] // Enter (main keyboard)
    [InlineData(0x11)] // Ctrl (left unless the panel says right)
    [InlineData(0x60)] // keypad 0
    public void IsExtendedKey_False(ushort vk) => Assert.False(InputMapping.IsExtendedKey(vk));

    [Fact]
    public void Modifiers_CoverBothSidesWithMatchingExtendedFlag()
    {
        Assert.Equal(8, InputMapping.Modifiers.Count);
        Assert.Equal(8, InputMapping.Modifiers.Select(m => m.VirtualKey).Distinct().Count());
        foreach (var (vk, scan, extended) in InputMapping.Modifiers)
        {
            Assert.NotEqual(0, scan);
            // The injector adds the extended flag by virtual key too; both must agree.
            Assert.Equal(extended, InputMapping.IsExtendedKey(vk));
        }
    }

    [Fact]
    public void Pause_GoesByVirtualKey_ItsScanCodeIsNumLock()
    {
        Assert.True(InputMapping.IsKeyOnly(0x13));
        Assert.False(InputMapping.IsKeyOnly(0x90));
        Assert.False(InputMapping.IsKeyOnly(0x41));
    }

    [Theory]
    [InlineData(MouseButton.XButton1, 1)]
    [InlineData(MouseButton.XButton2, 2)]
    [InlineData(MouseButton.Left, 0)]
    public void XButtonData_SaysWhichButton(MouseButton button, uint data) => Assert.Equal(data, InputMapping.XButtonData(button));
}
