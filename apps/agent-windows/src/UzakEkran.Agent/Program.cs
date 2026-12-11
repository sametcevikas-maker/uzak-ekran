using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Win32;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Capture;
using UzakEkran.Agent.Encode;
using UzakEkran.Agent.FileTransfer;
using UzakEkran.Agent.FileTransfer.Abstractions;
using UzakEkran.Agent.FileTransfer.Crypto;
using UzakEkran.Agent.FileTransfer.Models;
using UzakEkran.Agent.FileTransfer.Protocol;
using UzakEkran.Agent.FileTransfer.Service;
using UzakEkran.Agent.Input;
using UzakEkran.Agent.MeshVpn;
using MeshVpnModels = UzakEkran.Agent.MeshVpn.Models;
using UzakEkran.Agent.MeshVpn.ControlPlane;
using UzakEkran.Agent.MeshVpn.Crypto;
using UzakEkran.Agent.Network;
using UzakEkran.Agent.Recording;
using UzakEkran.Agent.Synergy;
using UzakEkran.Agent.WakeOnLan;
using UzakEkran.Agent.Print;
using CoreIVideoEncoder = UzakEkran.Agent.Core.Abstractions.IVideoEncoder;
using CoreIInputInjection = UzakEkran.Agent.Core.Abstractions.IInputInjection;
using UzakEkran.Agent.Synergy.Models;
using UzakEkran.Agent.Synergy.Protocol;
using UzakEkran.Agent.Updater;

namespace UzakEkran.Agent;

/// <summary>
/// UzakEkran Windows Agent - Main entry point
/// Runs as a Windows Service or console application
/// </summary>
internal sealed class Program
{
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    public static async Task<int> Main(string[] args)
    {
        // Ensure single instance
        var createdNew = false;
        _singleInstanceMutex = new Mutex(true, "Global\\UzakEkranAgentSingleInstance", out createdNew);

        if (!createdNew)
        {
            Console.WriteLine("Another instance is already running.");
            return 1;
        }

        try
        {
            // Handle command line arguments
            if (args.Length > 0)
            {
                return await HandleCommandLineAsync(args);
            }

            // Check for first-run setup
            var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddConsole();
                builder.SetMinimumLevel(LogLevel.Information);
            });
            var logger = loggerFactory.CreateLogger<Program>();

            // Use EXE directory (not BaseDirectory which is temp folder for single-file apps)
            var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "UzakEkran.Agent.exe");
            var appDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
            var wizard = new FirstRunWizard(appDirectory, logger);

            if (wizard.IsFirstRun())
            {
                Console.WriteLine("First run detected. Starting setup wizard...");
                var success = await wizard.RunAsync();
                if (!success)
                {
                    return 1;
                }
                // Reload configuration after wizard
            }

            // Run as hosted service
            var builder = Host.CreateApplicationBuilder(args);

            // Configuration - use EXE directory for config file
            builder.Configuration
                .SetBasePath(appDirectory)
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
                .AddJsonFile($"appsettings.{Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")}.json", optional: true)
                .AddEnvironmentVariables("UZEK_")
                .AddCommandLine(args);

            // Logging
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole(options =>
            {
                options.LogToStandardErrorThreshold = LogLevel.Trace;
            });
            builder.Logging.AddEventLog(settings =>
            {
                settings.SourceName = "UzakEkran Agent";
                settings.LogName = "Application";
            });
            builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
            builder.Logging.AddFilter("System", LogLevel.Warning);
            builder.Logging.SetMinimumLevel(LogLevel.Trace);

            // Services
            builder.Services.Configure<AgentConfig>(builder.Configuration.GetSection("Agent"));
            builder.Services.Configure<CaptureConfig>(builder.Configuration.GetSection("Agent:Capture"));
            builder.Services.Configure<InputConfig>(builder.Configuration.GetSection("Agent:Input"));
            builder.Services.Configure<NetworkConfig>(builder.Configuration.GetSection("Agent:Network"));
            builder.Services.Configure<UpdaterConfig>(builder.Configuration.GetSection("Agent:Updater"));
            builder.Services.Configure<LoggingConfig>(builder.Configuration.GetSection("Agent:Logging"));
            builder.Services.Configure<SynergyConfig>(builder.Configuration.GetSection("Agent:Synergy"));
            builder.Services.Configure<MeshVpnConfig>(builder.Configuration.GetSection("Agent:MeshVpn"));
            builder.Services.Configure<MeshVpnModels.MeshVpnSecurityConfig>(builder.Configuration.GetSection("Agent:MeshVpn:Security"));
            builder.Services.Configure<MeshVpnModels.NatTraversalConfig>(builder.Configuration.GetSection("Agent:MeshVpn:NatTraversal"));
            builder.Services.Configure<MeshVpnModels.DerpConfig>(builder.Configuration.GetSection("Agent:MeshVpn:Derp"));

            // Recording services
            builder.Services.Configure<RecordingConfig>(builder.Configuration.GetSection("Agent:Recording"));

            // Wake-on-LAN services
            builder.Services.Configure<WakeOnLanConfig>(builder.Configuration.GetSection("Agent:WakeOnLan"));

            // Multi-Monitor services
            builder.Services.Configure<MultiMonitorConfig>(builder.Configuration.GetSection("Agent:MultiMonitor"));

            // Audio services
            builder.Services.Configure<AudioConfig>(builder.Configuration.GetSection("Agent:Audio"));

            // Encoder services
            builder.Services.AddSingleton<CoreIVideoEncoder>(sp =>
            {
                var logger = sp.GetRequiredService<ILogger<MediaFoundationH264Encoder>>();
                var netConfig = sp.GetRequiredService<IOptions<NetworkConfig>>().Value;
                if (netConfig.EnableHardwareEncoding && netConfig.PreferredCodec.Equals("h264", StringComparison.OrdinalIgnoreCase))
                {
                    var encoder = new MediaFoundationH264Encoder(logger);
                    // Initialize with default values, will be reconfigured on connect
                    encoder.Initialize(1920, 1080, netConfig.TargetFrameRate, netConfig.TargetBitrateKbps, 60);
                    return encoder;
                }
                return VideoEncoderFactory.CreateBestEncoder(netConfig.PreferredCodec, netConfig.EnableHardwareEncoding, logger);
            });

            builder.Services.AddSingleton<BitrateController>(sp =>
            {
                var logger = sp.GetRequiredService<ILogger<BitrateController>>();
                var netConfig = sp.GetRequiredService<IOptions<NetworkConfig>>().Value;
                return new BitrateController(logger, new BitrateControllerConfig
                {
                    StartBitrateKbps = netConfig.TargetBitrateKbps,
                    MinBitrateKbps = 500,
                    MaxBitrateKbps = 30000
                });
            });

            // Synergy services
            builder.Services.AddSingleton<IScreenLayoutManager, ScreenLayoutManager>();
            builder.Services.AddSingleton<ScreenLayoutManager>();
            builder.Services.AddSingleton<EdgeDetector>();
            builder.Services.AddSingleton<SynergyProtocol>();
            builder.Services.AddSingleton<SynergyManager>();
            builder.Services.AddHostedService<SynergyManager>();

            // Multi-Monitor services
            builder.Services.AddSingleton<IMultiMonitorCapture, MultiMonitorCapturer>();
            builder.Services.AddSingleton<MultiMonitorCapturer>();

            // Audio services
            builder.Services.AddSingleton<IAudioCapture, WasapiAudioCapturer>();
            builder.Services.AddSingleton<WasapiAudioCapturer>();
            builder.Services.AddSingleton<IAudioEncoder>(sp =>
            {
                var logger = sp.GetRequiredService<ILogger<OpusAudioEncoder>>();
                var audioConfig = sp.GetRequiredService<IOptions<AudioConfig>>().Value;
                return AudioEncoderFactory.CreateBestEncoder(audioConfig.PreferredCodec, audioConfig.EnableHardwareEncoding, logger);
            });

            // Mesh VPN services
            builder.Services.AddHttpClient<MtlsClient>();
            builder.Services.AddSingleton<KeyManager>();
            builder.Services.AddSingleton<TransportEncryption>();
            builder.Services.AddSingleton<KeyRotationService>();
            builder.Services.AddSingleton<MtlsClient>();
            builder.Services.AddSingleton<NatTraversal>();
            builder.Services.AddSingleton<DerpClient>();
            builder.Services.AddSingleton<WireGuardManager>();
            builder.Services.AddSingleton<MeshTopology>();
            builder.Services.AddSingleton<MeshVpnManager>();
            builder.Services.AddHostedService<MeshVpnManager>();

            // Recording services
            builder.Services.AddSingleton<SessionRecorder>();
            builder.Services.AddHostedService<RecordingHostedService>();

            // Wake-on-LAN services
            builder.Services.AddSingleton<IWakeOnLanService, WakeOnLanService>();
            builder.Services.AddHostedService<WakeOnLanHostedService>();

            // Print services
            builder.Services.Configure<RemotePrintConfig>(builder.Configuration.GetSection("Agent:RemotePrint"));
            builder.Services.AddSingleton<IPrintService, WindowsPrintService>();
            builder.Services.AddSingleton<WindowsPrintService>();

            // File Transfer services
            builder.Services.Configure<FileTransferConfig>(builder.Configuration.GetSection("Agent:FileTransfer"));
            builder.Services.AddSingleton<IChecksumCalculator, Blake3Checksum>();
            builder.Services.AddSingleton<IFileTransferProtocol, FileTransferProtocol>();
            builder.Services.AddSingleton<IFileTransferService, FileTransferService>();

            builder.Services.AddHttpClient<WebRtcClient>();
            builder.Services.AddSingleton<ICapturer, WgcCapturer>();
            builder.Services.AddSingleton<CoreIInputInjection, InputInjector>();
            builder.Services.AddSingleton<WebRtcClient>(sp => new WebRtcClient(
                sp.GetRequiredService<ILogger<WebRtcClient>>(),
                sp.GetRequiredService<IOptions<NetworkConfig>>(),
                sp.GetRequiredService<ICapturer>(),
                sp.GetRequiredService<CoreIInputInjection>(),
                sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(WebRtcClient)),
                sp.GetRequiredService<CoreIVideoEncoder>(),
                sp.GetRequiredService<BitrateController>(),
                sp.GetRequiredService<SynergyManager>(),
                sp.GetRequiredService<SessionRecorder>()));
            // Register WebRtcClient as ISynergyTransport for SynergyManager
            builder.Services.AddSingleton<ISynergyTransport>(sp => sp.GetRequiredService<WebRtcClient>());
            builder.Services.AddSingleton<AutoUpdater>();
            builder.Services.AddHostedService<AgentHostedService>();

            // Windows Service support
            if (Environment.UserInteractive == false || args.Contains("--service"))
            {
                builder.Services.AddWindowsService(options =>
                {
                    options.ServiceName = "UzakEkran Agent";
                });
            }

            var host = builder.Build();

            // Initialize directories
            InitializeDirectories(host.Services.GetRequiredService<ILogger<Program>>());

            await host.RunAsync();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Fatal error: {ex}");
            return 1;
        }
        finally
        {
            _singleInstanceMutex.ReleaseMutex();
            _singleInstanceMutex.Dispose();
        }
    }

    private static async Task<int> HandleCommandLineAsync(string[] args)
    {
        var command = args[0].ToLowerInvariant();

        return command switch
        {
            "install" => await InstallServiceAsync(args.Skip(1).ToArray()),
            "uninstall" => await UninstallServiceAsync(),
            "start" => await StartServiceAsync(),
            "stop" => await StopServiceAsync(),
            "register" => await RegisterNodeAsync(args.Skip(1).ToArray()),
            "unregister" => await UnregisterNodeAsync(args.Skip(1).ToArray()),
            "update" => await RunUpdateAsync(args.Skip(1).ToArray()),
            "version" => ShowVersion(),
            "help" or "-h" or "--help" => ShowHelp(),
            _ => ShowHelp()
        };
    }

    private static Task<int> InstallServiceAsync(string[] args)
    {
        Console.WriteLine("Installing UzakEkran Agent as Windows Service...");

        var exePath = Environment.ProcessPath ?? AppContext.BaseDirectory + "UzakEkran.Agent.exe";
        var serviceName = "UzakEkran Agent";

        try
        {
            // Create service using sc.exe
            var psi = new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = $"create \"{serviceName}\" binPath= \"\\\"{exePath}\\\" --service\" start= auto DisplayName= \"UzakEkran Remote Desktop Agent\"",
                Verb = "runas",
                UseShellExecute = true
            };
            Process.Start(psi)?.WaitForExit();

            // Set description
            psi = new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = $"description \"{serviceName}\" \"UzakEkran Remote Desktop Agent - Provides remote desktop access via mesh VPN\"",
                Verb = "runas",
                UseShellExecute = true
            };
            Process.Start(psi)?.WaitForExit();

            // Set failure actions
            psi = new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = $"failure \"{serviceName}\" reset= 86400 actions= restart/5000/restart/10000/restart/60000",
                Verb = "runas",
                UseShellExecute = true
            };
            Process.Start(psi)?.WaitForExit();

            Console.WriteLine("Service installed successfully.");
            Console.WriteLine("Run 'UzakEkran.Agent.exe start' to start the service.");
            return Task.FromResult(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to install service: {ex.Message}");
            return Task.FromResult(1);
        }
    }

    private static Task<int> UninstallServiceAsync()
    {
        Console.WriteLine("Uninstalling UzakEkran Agent service...");

        var serviceName = "UzakEkran Agent";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = $"stop \"{serviceName}\"",
                Verb = "runas",
                UseShellExecute = true
            };
            Process.Start(psi)?.WaitForExit();

            psi = new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = $"delete \"{serviceName}\"",
                Verb = "runas",
                UseShellExecute = true
            };
            Process.Start(psi)?.WaitForExit();

            Console.WriteLine("Service uninstalled successfully.");
            return Task.FromResult(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to uninstall service: {ex.Message}");
            return Task.FromResult(1);
        }
    }

    private static Task<int> StartServiceAsync()
    {
        var serviceName = "UzakEkran Agent";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = $"start \"{serviceName}\"",
                Verb = "runas",
                UseShellExecute = true
            };
            Process.Start(psi)?.WaitForExit();
            Console.WriteLine("Service started.");
            return Task.FromResult(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to start service: {ex.Message}");
            return Task.FromResult(1);
        }
    }

    private static Task<int> StopServiceAsync()
    {
        var serviceName = "UzakEkran Agent";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = $"stop \"{serviceName}\"",
                Verb = "runas",
                UseShellExecute = true
            };
            Process.Start(psi)?.WaitForExit();
            Console.WriteLine("Service stopped.");
            return Task.FromResult(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to stop service: {ex.Message}");
            return Task.FromResult(1);
        }
    }

    private static async Task<int> RegisterNodeAsync(string[] args)
    {
        Console.WriteLine("Registering node with control plane...");
        // TODO: Implement node registration
        await Task.CompletedTask;
        return 0;
    }

    private static async Task<int> UnregisterNodeAsync(string[] args)
    {
        Console.WriteLine("Unregistering node from control plane...");
        await Task.CompletedTask;
        return 0;
    }

    private static async Task<int> RunUpdateAsync(string[] args)
    {
        Console.WriteLine("Checking for updates...");
        // TODO: Implement update check
        await Task.CompletedTask;
        return 0;
    }

    private static int ShowVersion()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.1";
        Console.WriteLine($"UzakEkran Agent v{version}");
        return 0;
    }

    private static int ShowHelp()
    {
        Console.WriteLine(@"
UzakEkran Agent - Remote Desktop Agent for Windows

Usage: UzakEkran.Agent.exe [command]

Commands:
  install      Install as Windows Service (requires admin)
  uninstall    Uninstall Windows Service (requires admin)
  start        Start the Windows Service
  stop         Stop the Windows Service
  register     Register this node with control plane
  unregister   Unregister this node from control plane
  update       Check for and apply updates
  version      Show version information
  help         Show this help message

Running without arguments starts the agent as a console application.
Use --service flag to run as Windows Service.

Configuration: appsettings.json in the application directory
");
        return 0;
    }

    private static void InitializeDirectories(ILogger logger)
    {
        try
        {
            var dirs = new[]
            {
                @"C:\ProgramData\UzakEkran\Logs",
                @"C:\ProgramData\UzakEkran\Data",
                @"C:\ProgramData\UzakEkran\Updates",
                @"C:\ProgramData\UzakEkran\Temp"
            };

            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                    logger.LogInformation("Created directory: {Dir}", dir);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to initialize directories");
        }
    }
}

/// <summary>
/// Hosted service that runs the agent
/// </summary>
internal sealed class AgentHostedService : IHostedService
{
    private readonly ILogger<AgentHostedService> _logger;
    private readonly WebRtcClient _webRtcClient;
    private readonly MeshVpnManager _meshVpnManager;
    private readonly AutoUpdater _updater;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly AgentConfig _config;
    private readonly MultiMonitorCapturer? _multiMonitorCapturer;
    private readonly MultiMonitorConfig? _multiMonitorConfig;

    public AgentHostedService(
        ILogger<AgentHostedService> logger,
        WebRtcClient webRtcClient,
        MeshVpnManager meshVpnManager,
        AutoUpdater updater,
        IHostApplicationLifetime lifetime,
        Microsoft.Extensions.Options.IOptions<AgentConfig> config,
        MultiMonitorCapturer? multiMonitorCapturer = null,
        Microsoft.Extensions.Options.IOptions<MultiMonitorConfig>? multiMonitorConfig = null)
    {
        _logger = logger;
        _webRtcClient = webRtcClient;
        _meshVpnManager = meshVpnManager;
        _updater = updater;
        _lifetime = lifetime;
        _config = config.Value;
        _multiMonitorCapturer = multiMonitorCapturer;
        _multiMonitorConfig = multiMonitorConfig?.Value;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting UzakEkran Agent...");

        // Validate configuration
        if (string.IsNullOrEmpty(_config.ControlPlaneUrl))
        {
            _logger.LogError("ControlPlaneUrl not configured. Set Agent:ControlPlaneUrl in appsettings.json");
            _lifetime.StopApplication();
            return;
        }

        if (string.IsNullOrEmpty(_config.PrivateKey))
        {
            _logger.LogError("PrivateKey not configured. Generate a key pair and set Agent:PrivateKey in appsettings.json");
            _lifetime.StopApplication();
            return;
        }

        // Initialize Multi-Monitor capture if enabled
        if (_multiMonitorConfig?.Enabled == true && _multiMonitorCapturer != null)
        {
            _logger.LogInformation("Initializing Multi-Monitor capture...");
            var initialized = await _multiMonitorCapturer.InitializeAsync(cancellationToken);
            if (initialized)
            {
                // Start capturing from all monitors by default
                var monitorIds = _multiMonitorCapturer.CurrentLayout.Monitors.Select(m => m.Id).ToList();
                if (monitorIds.Count > 0)
                {
                    await _multiMonitorCapturer.StartAsync(monitorIds, cancellationToken);
                    _logger.LogInformation("Multi-Monitor capture started for {Count} monitors", monitorIds.Count);
                }
            }
            else
            {
                _logger.LogWarning("Multi-Monitor capture initialization failed, falling back to single monitor capture");
            }
        }

        // Connect Mesh VPN to WebRTC for signaling
        _webRtcClient.MeshVpnMessageReceived += msg => _meshVpnManager.HandleMeshVpnMessage(msg);

        // Connect to control plane
        var connected = await _webRtcClient.ConnectAsync(
            _config.NodeId,
            _config.ControlPlaneUrl,
            cancellationToken);

        if (!connected)
        {
            _logger.LogError("Failed to connect to control plane");
            _lifetime.StopApplication();
            return;
        }

        // Start Mesh VPN
        await _meshVpnManager.StartAsync(_config.NodeId, _config.ControlPlaneUrl, cancellationToken);

        _logger.LogInformation("Agent connected successfully");

        // Start auto-updater
        _updater.Start(_config.Updater);

        // Subscribe to events
        _webRtcClient.Connected += peerId => _logger.LogInformation("Peer connected: {PeerId}", peerId);
        _webRtcClient.Disconnected += peerId => _logger.LogWarning("Peer disconnected: {PeerId}", peerId);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Stopping UzakEkran Agent...");

        _updater.Stop();
        await _webRtcClient.DisconnectAsync();
        await _meshVpnManager.StopAsync(cancellationToken);

        _logger.LogInformation("Agent stopped");
    }
}