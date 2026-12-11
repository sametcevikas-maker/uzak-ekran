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
using UzakEkran.Agent.Input.Clipboard;
using UzakEkran.Agent.MeshVpn;
using MeshVpnModels = UzakEkran.Agent.MeshVpn.Models;
using UzakEkran.Agent.MeshVpn.ControlPlane;
using UzakEkran.Agent.MeshVpn.Crypto;
using UzakEkran.Agent.Network;
using UzakEkran.Agent.Synergy;
using UzakEkran.Agent.Synergy.Models;
using UzakEkran.Agent.Synergy.Protocol;
using UzakEkran.Agent.Updater;
using UzakEkran.Agent.WakeOnLan;
using UzakEkran.Agent.Print;
using CoreIVideoEncoder = UzakEkran.Agent.Core.Abstractions.IVideoEncoder;
using CoreIInputInjection = UzakEkran.Agent.Core.Abstractions.IInputInjection;
using CoreIInputInjector = UzakEkran.Agent.Core.Abstractions.IInputInjection;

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
        // Explorer commands run beside the agent, so they come before the single-instance check.
        if (args.Length > 0)
        {
            switch (args[0].ToLowerInvariant())
            {
                case "send-to":
                    return await SendToShell.SendAsync(args.Skip(1).ToArray());
                case "shell-install":
                    SendToShell.Install();
                    Console.WriteLine("Explorer 'Gönder' menüsü eklendi.");
                    return 0;
                case "shell-uninstall":
                    SendToShell.Uninstall();
                    Console.WriteLine("Explorer 'Gönder' menüsü kaldırıldı.");
                    return 0;
            }
        }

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
            builder.Services.Configure<ClipboardSyncConfig>(builder.Configuration.GetSection("Agent:Clipboard"));
            builder.Services.Configure<FileTransferConfig>(builder.Configuration.GetSection("Agent:FileTransfer"));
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

            // Synergy services - use extension method from remote
            builder.Services.AddSynergy();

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

            // Clipboard services
            builder.Services.AddSingleton<IInputInjector, InputInjector>();
            builder.Services.AddSingleton<IClipboardAccess, WindowsClipboard>();
            builder.Services.AddSingleton<ClipboardSyncService>();

            // File Transfer services
            builder.Services.Configure<FileTransferConfig>(builder.Configuration.GetSection("Agent:FileTransfer"));
            builder.Services.AddSingleton<IChecksumCalculator, Blake3Checksum>();
            builder.Services.AddSingleton<IFileTransferProtocol, FileTransferProtocol>();
            builder.Services.AddSingleton<IFileTransferService, FileTransferService>();

            builder.Services.AddHttpClient<WebRtcClient>();
            builder.Services.AddHttpClient(nameof(ControlPlaneAuthClient), c => c.Timeout = TimeSpan.FromSeconds(15));
            builder.Services.AddSingleton(sp => new ControlPlaneAuthClient(
                sp.GetRequiredService<IOptions<AgentConfig>>().Value,
                sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(ControlPlaneAuthClient)),
                sp.GetRequiredService<ILogger<ControlPlaneAuthClient>>()));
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
                authClient: sp.GetRequiredService<ControlPlaneAuthClient>(),
                clipboardSync: sp.GetRequiredService<ClipboardSyncService>(),
                fileTransfer: sp.GetRequiredService<FileTransferService>()));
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

            // SynergyManager sends through WebRtcClient (ISynergyTransport), so WebRtcClient
            // cannot take it in its constructor. Attach it once both exist so that incoming
            // "synergy" data-channel messages reach the manager.
            host.Services.GetRequiredService<WebRtcClient>()
                .AttachSynergyManager(host.Services.GetRequiredService<SynergyManager>());

            // Shared clipboard (roadmap 3.4-3.6): watch the local clipboard for the agent's lifetime.
            host.Services.GetRequiredService<ClipboardSyncService>().Start();

            // Explorer "Send to" entries (roadmap 4.3) belong to the signed-in user, so a
            // service (session 0) does not add them; run "shell-install" as the user instead.
            if (Environment.UserInteractive &&
                host.Services.GetRequiredService<IOptions<FileTransferConfig>>().Value.ShellIntegration)
            {
                try { SendToShell.Install(); }
                catch (Exception ex)
                {
                    host.Services.GetRequiredService<ILogger<Program>>().LogWarning(ex, "Explorer 'Send to' entries could not be added");
                }
            }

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

    /// <summary>
    /// `register`: registers this node with the control plane using appsettings.json
    /// (and UZEK_ environment variables) and reports the result. Useful to check the
    /// enrollment key and connectivity before installing the service.
    /// </summary>
    private static async Task<int> RegisterNodeAsync(string[] args)
    {
        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "UzakEkran.Agent.exe");
        var appDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        var configuration = new ConfigurationBuilder()
            .SetBasePath(appDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables("UZEK_")
            .AddCommandLine(args)
            .Build();

        var config = new AgentConfig();
        configuration.GetSection("Agent").Bind(config);
        // `register --enrollment-key KEY` or UZEK_ENROLLMENT_KEY override the file.
        var keyFromArgs = configuration["enrollment-key"] ?? Environment.GetEnvironmentVariable("UZEK_ENROLLMENT_KEY");
        if (!string.IsNullOrEmpty(keyFromArgs))
        {
            config.EnrollmentKey = keyFromArgs;
        }

        using var loggerFactory = LoggerFactory.Create(b => b.AddConsole().SetMinimumLevel(LogLevel.Warning));
        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var client = new ControlPlaneAuthClient(config, http, loggerFactory.CreateLogger<ControlPlaneAuthClient>());

        Console.WriteLine($"Control plane: {config.ControlPlaneUrl}");
        Console.WriteLine($"Node ID:       {config.NodeId}");
        var result = await client.RegisterAsync();
        Console.WriteLine(DescribeRegistration(result));
        return result.Status == RegistrationStatus.Success ? 0 : 2;
    }

    /// <summary>Turkish, user-facing explanation of a registration result.</summary>
    internal static string DescribeRegistration(RegistrationResult result) => result.Status switch
    {
        RegistrationStatus.Success => "✓ Kayıt başarılı. Cihaz panelde görünecek.",
        RegistrationStatus.Unreachable => $"✗ Sunucuya ulaşılamadı ({result.Message}). Adresi ve ağı kontrol edin.",
        RegistrationStatus.EnrollmentKeyRejected =>
            "✗ Kayıt anahtarı reddedildi. Sunucudaki UZEK_ENROLLMENT_KEY değerini appsettings.json içinde " +
            "Agent:EnrollmentKey olarak girin (veya `register --enrollment-key ANAHTAR`).",
        RegistrationStatus.ClockSkew => "✗ Bilgisayar saati sunucudan 5 dakikadan fazla farklı. Saati eşitleyin.",
        RegistrationStatus.SignatureRejected => $"✗ İmza reddedildi ({result.Message}).",
        RegistrationStatus.Conflict =>
            $"✗ Çakışma: {result.Message}. Bu Node ID başka bir anahtarla kayıtlı (ya da bu anahtar başka bir Node ID ile). " +
            "Eski cihazı panelden silin veya appsettings.json'da farklı bir NodeId kullanın.",
        RegistrationStatus.InvalidConfiguration => $"✗ Yapılandırma hatası: {result.Message}",
        _ => $"✗ Kayıt reddedildi: {result.Message}",
    };

    private static Task<int> UnregisterNodeAsync(string[] args)
    {
        // Deleting a node is a panel (user) operation: DELETE /api/v1/nodes/{id}
        // needs a signed-in user's token, which the agent does not have.
        Console.WriteLine("Cihaz kaydını silmek için panelde Cihazlar sayfasından silin.");
        Console.WriteLine("Silinen cihaz yeniden çalıştırılırsa kendini tekrar kaydeder; önce servisi durdurun (`uninstall`).");
        return Task.FromResult(0);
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
  register     Register this node with the control plane and report the result
               (--enrollment-key KEY overrides Agent:EnrollmentKey)
  unregister   Explains how to remove this node (done from the panel)
  update       Check for and apply updates
  send-to FILE...   Offer files to the connected panel (used by Explorer)
  shell-install     Add 'Send to > Uzak Ekran paneline gönder' for this user
  shell-uninstall   Remove those Explorer entries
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
    private readonly ControlPlaneAuthClient _auth;
    private readonly MultiMonitorCapturer? _multiMonitorCapturer;
    private readonly MultiMonitorConfig? _multiMonitorConfig;
    private CancellationTokenSource? _runCts;
    private Task? _runTask;

    public AgentHostedService(
        ILogger<AgentHostedService> logger,
        WebRtcClient webRtcClient,
        MeshVpnManager meshVpnManager,
        AutoUpdater updater,
        IHostApplicationLifetime lifetime,
        Microsoft.Extensions.Options.IOptions<AgentConfig> config,
        ControlPlaneAuthClient auth,
        MultiMonitorCapturer? multiMonitorCapturer = null,
        Microsoft.Extensions.Options.IOptions<MultiMonitorConfig>? multiMonitorConfig = null)
    {
        _auth = auth;
        _logger = logger;
        _webRtcClient = webRtcClient;
        _meshVpnManager = meshVpnManager;
        _updater = updater;
        _lifetime = lifetime;
        _config = config.Value;
        _multiMonitorCapturer = multiMonitorCapturer;
        _multiMonitorConfig = multiMonitorConfig?.Value;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting UzakEkran Agent...");

        if (string.IsNullOrEmpty(_config.ControlPlaneUrl))
        {
            _logger.LogError("ControlPlaneUrl not configured. Set Agent:ControlPlaneUrl in appsettings.json");
            _lifetime.StopApplication();
            return Task.CompletedTask;
        }

        // Register and connect in the background so a control plane that is down at
        // boot does not stop the service: transient failures are retried with backoff.
        _runCts = new CancellationTokenSource();
        _runTask = Task.Run(() => RunAsync(_runCts.Token));
        return Task.CompletedTask;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(5);
        var maxDelay = TimeSpan.FromMinutes(2);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var result = await _auth.RegisterAsync(ct);
                if (result.Status == RegistrationStatus.Success)
                {
                    break;
                }
                _logger.LogError("Registration failed: {Description}", Program.DescribeRegistration(result));
                if (!result.IsTransient)
                {
                    // Needs a config or server change; retrying would only spam the server.
                    _lifetime.StopApplication();
                    return;
                }
                _logger.LogInformation("Retrying registration in {Delay}s", (int)delay.TotalSeconds);
                await Task.Delay(delay, ct);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, maxDelay.Ticks));
            }

            // Initialize Multi-Monitor capture if enabled
            if (_multiMonitorConfig?.Enabled == true && _multiMonitorCapturer != null)
            {
                _logger.LogInformation("Initializing Multi-Monitor capture...");
                var initialized = await _multiMonitorCapturer.InitializeAsync(ct);
                if (initialized)
                {
                    // Start capturing from all monitors by default
                    var monitorIds = _multiMonitorCapturer.CurrentLayout.Monitors.Select(m => m.Id).ToList();
                    if (monitorIds.Count > 0)
                    {
                        await _multiMonitorCapturer.StartAsync(monitorIds, ct);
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
                ct);

            if (!connected)
            {
                _logger.LogError("Failed to connect to control plane");
                _lifetime.StopApplication();
                return;
            }

            // Start Mesh VPN
            await _meshVpnManager.StartAsync(_config.NodeId, _config.ControlPlaneUrl, ct);

            _logger.LogInformation("Agent connected successfully");

            // Start auto-updater
            _updater.Start(_config.Updater);

            // Subscribe to events
            _webRtcClient.Connected += peerId => _logger.LogInformation("Peer connected: {PeerId}", peerId);
            _webRtcClient.Disconnected += peerId => _logger.LogWarning("Peer disconnected: {PeerId}", peerId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Stopping UzakEkran Agent...");

        _runCts?.Cancel();
        if (_runTask != null)
        {
            try { await _runTask.WaitAsync(cancellationToken); } catch (OperationCanceledException) { }
        }

        _updater.Stop();
        await _webRtcClient.DisconnectAsync();
        await _meshVpnManager.StopAsync(cancellationToken);

        _logger.LogInformation("Agent stopped");
    }
}