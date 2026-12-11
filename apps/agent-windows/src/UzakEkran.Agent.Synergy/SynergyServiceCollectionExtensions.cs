using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using UzakEkran.Agent.Synergy.Protocol;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// DI registration for the KVM (Synergy) services.
/// </summary>
public static class SynergyServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Synergy services. The caller must also register
    /// <see cref="UzakEkran.Agent.Core.Abstractions.IInputInjection"/> and <see cref="ISynergyTransport"/>,
    /// and bind <see cref="Models.SynergyConfig"/>.
    /// </summary>
    public static IServiceCollection AddSynergy(this IServiceCollection services)
    {
        services.AddSingleton<ScreenLayoutManager>();
        services.AddSingleton<IScreenLayoutManager>(sp => sp.GetRequiredService<ScreenLayoutManager>());
        services.AddSingleton<EdgeDetector>();
        services.AddSingleton<SynergyProtocol>();
        services.AddSingleton<ICursorPositionProvider, Win32CursorPositionProvider>();
        services.AddSingleton<SynergyManager>();
        // Same instance as the singleton: AddHostedService<SynergyManager>() would build a second one.
        services.AddHostedService(sp => sp.GetRequiredService<SynergyManager>());
        return services;
    }
}
