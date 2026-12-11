using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UzakEkran.Agent.Synergy;
using UzakEkran.Agent.Synergy.Models;
using Xunit;

namespace UzakEkran.Agent.Input.Tests;

/// <summary>
/// Guards the DI wiring that Program.cs relies on: every Synergy dependency must be
/// registered, and the hosted service must be the same instance as the singleton.
/// </summary>
public class SynergyRegistrationTests
{
    private sealed class NullTransport : ISynergyTransport
    {
        public void Send(byte[] data) { }
        public Task SendAsync(string peerId, byte[] data, CancellationToken ct = default) => Task.CompletedTask;
        public event Action<string, byte[]>? DataReceived { add { } remove { } }
    }

    [Fact]
    public void AddSynergy_ValidatesAndRegistersOneManager()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.Configure<SynergyConfig>(_ => { });
        services.AddSingleton<UzakEkran.Agent.Core.Abstractions.IInputInjection>(_ => throw new InvalidOperationException("not constructed in this test"));
        services.AddSingleton<ISynergyTransport, NullTransport>();
        services.AddSynergy();

        // ValidateOnBuild fails if any constructor dependency (e.g. IScreenLayoutManager) is missing.
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        var hosted = services.Where(d => d.ServiceType == typeof(IHostedService)).ToList();
        Assert.Single(hosted);
        Assert.NotNull(hosted[0].ImplementationFactory);
        Assert.Same(provider.GetRequiredService<IScreenLayoutManager>(), provider.GetRequiredService<ScreenLayoutManager>());
    }

    [Fact]
    public void Hotkey_DefaultParses()
    {
        Assert.True(GlobalHotkey.TryParse(new HotkeyConfig(), out var mods, out var vk));
        Assert.Equal(0x0002u | 0x0001u | 0x0004u, mods);
        Assert.Equal((uint)'M', vk);
        Assert.True(GlobalHotkey.TryParse(new HotkeyConfig { Modifiers = new() { "ctrl" }, Key = "F12" }, out _, out vk));
        Assert.Equal(0x7Bu, vk);
        Assert.False(GlobalHotkey.TryParse(new HotkeyConfig { Modifiers = new(), Key = "M" }, out _, out _));
        Assert.False(GlobalHotkey.TryParse(new HotkeyConfig { Key = "??" }, out _, out _));
    }
}
