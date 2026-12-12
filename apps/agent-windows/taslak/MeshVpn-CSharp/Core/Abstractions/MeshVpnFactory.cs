using System;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Factory for creating platform-specific Mesh VPN implementations.
/// </summary>
public static class MeshVpnFactory
{
    /// <summary>
    /// Registers the appropriate Mesh VPN platform implementation for the current OS.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configureOptions">Optional configuration for platform-specific options.</param>
    /// <returns>Service collection for chaining.</returns>
    public static IServiceCollection AddMeshVpn(this IServiceCollection services, Action<MeshVpnPlatformOptions>? configureOptions = null)
    {
        var options = new MeshVpnPlatformOptions();
        configureOptions?.Invoke(options);
        options.Validate();

        // Register platform-specific implementation
        // Note: Actual platform implementations are in separate projects:
        // - UzakEkran.Agent.MeshVpn.Windows (WireGuardWindows)
        // - UzakEkran.Agent.MeshVpn.MacOS (WireGuardMacOS)
        // - UzakEkran.Agent.MeshVpn.Linux (WireGuardLinux)
        // - UzakEkran.Agent.MeshVpn.Derp (DerpClient)
        //
        // The host application (UzakEkran.Agent) should reference the appropriate platform project
        // and register the implementation there, or use a plugin loading mechanism.
        //
        // This factory provides the options and base registration; platform-specific
        // registration happens in the host project's Program.cs

        // Register platform options
        services.AddSingleton(options);

        // Register DERP client options
        services.AddSingleton(options.DerpOptions);

        return services;
    }
}

/// <summary>
/// Options for Mesh VPN platform selection and configuration.
/// </summary>
public sealed class MeshVpnPlatformOptions
{
    /// <summary>
    /// Whether to prefer kernel-mode WireGuard implementation over userspace.
    /// Default: true
    /// </summary>
    public bool PreferKernel { get; set; } = true;

    /// <summary>
    /// DERP client options.
    /// </summary>
    public DerpClientOptions DerpOptions { get; set; } = new();

    /// <summary>
    /// Force a specific implementation regardless of platform.
    /// Values: "kernel", "userspace", "auto" (default)
    /// </summary>
    public string ForcedImplementation { get; set; } = "auto";

    /// <summary>
    /// Validates the options.
    /// </summary>
    public void Validate()
    {
        var validImplementations = new[] { "auto", "kernel", "userspace" };
        if (!validImplementations.Contains(ForcedImplementation))
        {
            throw new ArgumentException($"ForcedImplementation must be one of: {string.Join(", ", validImplementations)}");
        }
    }
}

/// <summary>
/// DERP client configuration options (shared across platforms).
/// </summary>
public sealed class DerpClientOptions
{
    /// <summary>
    /// Client version for User-Agent header.
    /// </summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>
    /// JSON serializer options for DERP wire protocol.
    /// </summary>
    public System.Text.Json.JsonSerializerOptions JsonOptions { get; set; } = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Connection timeout.
    /// </summary>
    public TimeSpan ConnectionTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Keepalive interval.
    /// </summary>
    public TimeSpan KeepaliveInterval { get; set; } = TimeSpan.FromSeconds(25);
}