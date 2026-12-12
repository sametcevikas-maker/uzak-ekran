using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class HeldInputTests
{
    private static HeldInput.HeldKey Key(ushort vk, ushort scan = 0, bool ext = false) => new(vk, scan, ext);

    [Fact]
    public void ReleasedKeysAreNotReleasedAgain()
    {
        var held = new HeldInput();
        held.KeyDown(Key(0x41, 0x1E));
        held.KeyUp(Key(0x41, 0x1E));
        Assert.Empty(held.TakeAll().Keys);
    }

    [Fact]
    public void HeldKeysAndButtonsAreTakenOnce()
    {
        var held = new HeldInput();
        held.KeyDown(Key(0x5B, 0x5B, true)); // left Windows key
        held.KeyDown(Key(0x11, 0x1D));       // left Ctrl
        held.ButtonDown(0);
        held.ButtonDown(1);
        held.ButtonUp(1);

        var (keys, buttons) = held.TakeAll();
        Assert.Equal(2, keys.Count);
        Assert.Contains(Key(0x5B, 0x5B, true), keys);
        Assert.Equal(new byte[] { 0 }, buttons);

        var again = held.TakeAll();
        Assert.Empty(again.Keys);
        Assert.Empty(again.Buttons);
    }

    [Fact]
    public void AutoRepeatIsOneHeldKey()
    {
        var held = new HeldInput();
        for (var i = 0; i < 5; i++) held.KeyDown(Key(0x10, 0x2A));
        Assert.Single(held.TakeAll().Keys);
    }

    [Fact]
    public void KeysMatchByScanCodeWhenSent()
    {
        var held = new HeldInput();
        // Same physical key, the virtual key differs (layout switched while it was down).
        held.KeyDown(Key(0xBA, 0x27));
        held.KeyUp(Key(0x53, 0x27));
        // Left and right Ctrl share a scan code; only the extended flag tells them apart.
        held.KeyDown(Key(0x11, 0x1D, true));
        held.KeyUp(Key(0x11, 0x1D, false));
        var keys = held.TakeAll().Keys;
        Assert.Equal(new[] { Key(0x11, 0x1D, true) }, keys);
    }

    [Fact]
    public void KeysWithoutScanCodeMatchByVirtualKey()
    {
        var held = new HeldInput();
        held.KeyDown(Key(0x13));
        held.KeyUp(Key(0x13));
        Assert.Empty(held.TakeAll().Keys);
    }
}
