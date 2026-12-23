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
using UzakEkran.Agent.Core.Configuration;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Capture;
using UzakEkran.Agent.Encode;
using UzakEkran.Agent.Input;
using UzakEkran.Agent.Mesh;
using UzakEkran.Agent.Network;
using UzakEkran.Agent.Input.Clipboard;
using UzakEkran.Agent.FileTransfer;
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
        // Explorer commands run beside the agent, so they come before the single-instance check.
        // So does `register`: it only talks to the control plane (and with --save edits
        // appsettings.json), so a key can be checked while the agent keeps running.
        if (args.Length > 0)
        {
            switch (args[0].ToLowerInvariant())
            {
                case "register":
                    return await RegisterNodeAsync(args.Skip(1).ToArray());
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
            // The log is read next to the control plane's, which has times.
            builder.Logging.AddSimpleConsole(options => options.TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff ");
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
            // UZEK_ENROLLMENT_KEY (the server's variable name) fills an empty Agent:EnrollmentKey,
            // as it does for `register`, the setup wizard and meshd.
            builder.Services.PostConfigure<AgentConfig>(c =>
            {
                if (string.IsNullOrWhiteSpace(c.EnrollmentKey) &&
                    Environment.GetEnvironmentVariable("UZEK_ENROLLMENT_KEY") is { Length: > 0 } envKey)
                {
                    c.EnrollmentKey = envKey.Trim();
                }
            });
            builder.Services.Configure<CaptureConfig>(builder.Configuration.GetSection("Agent:Capture"));
            // The GPU conversion scales to the video size the encoders and the mouse mapping use.
            builder.Services.AddOptions<CaptureConfig>().PostConfigure<IOptions<NetworkConfig>>((capture, network) =>
            {
                if (capture.OutputMaxHeight <= 0)
                {
                    capture.OutputMaxHeight = network.Value.MaxVideoHeight;
                }
            });
            builder.Services.Configure<InputConfig>(builder.Configuration.GetSection("Agent:Input"));
            builder.Services.Configure<NetworkConfig>(builder.Configuration.GetSection("Agent:Network"));
            builder.Services.Configure<UpdaterConfig>(builder.Configuration.GetSection("Agent:Updater"));
            builder.Services.Configure<LoggingConfig>(builder.Configuration.GetSection("Agent:Logging"));
            builder.Services.Configure<SynergyConfig>(builder.Configuration.GetSection("Agent:Synergy"));
            builder.Services.Configure<ClipboardSyncConfig>(builder.Configuration.GetSection("Agent:Clipboard"));
            builder.Services.Configure<FileTransferConfig>(builder.Configuration.GetSection("Agent:FileTransfer"));
            builder.Services.Configure<MeshConfig>(builder.Configuration.GetSection("Agent:Mesh"));

            // Recording services
            builder.Services.Configure<RecordingConfig>(builder.Configuration.GetSection("Agent:Recording"));

            // Wake-on-LAN services
            builder.Services.Configure<WakeOnLanConfig>(builder.Configuration.GetSection("Agent:WakeOnLan"));

            // Multi-Monitor services
            builder.Services.Configure<MultiMonitorConfig>(builder.Configuration.GetSection("Agent:MultiMonitor"));

            // Audio services
            builder.Services.Configure<AudioConfig>(builder.Configuration.GetSection("Agent:Audio"));

            // Encoder services
            // H.264 on the GPU (Media Foundation, checked at start-up) and VP8 on libvpx; each panel
            // session gets H.264 when its browser takes it, VP8 otherwise (CapturerVideoSource).
            builder.Services.AddSingleton<CoreIVideoEncoder>(sp =>
            {
                var logger = sp.GetRequiredService<ILogger<SelectableVideoEncoder>>();
                var netConfig = sp.GetRequiredService<IOptions<NetworkConfig>>().Value;
                return VideoEncoderFactory.CreateEncoders(new VideoEncoderOptions(
                    PreferredCodec: netConfig.PreferredCodec,
                    EnableHardware: netConfig.EnableHardwareEncoding,
                    AllowSoftwareH264: netConfig.AllowSoftwareH264,
                    // Must match the size WebRtcClient maps remote mouse positions from.
                    MaxEncodeHeight: netConfig.MaxVideoHeight), logger);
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
            builder.Services.AddSynergy();

            // Multi-Monitor services
            // Tek örnek: arayüz ve somut tür aynı nesneyi verir.
            builder.Services.AddSingleton<MultiMonitorCapturer>();
            builder.Services.AddSingleton<IMultiMonitorCapture>(sp => sp.GetRequiredService<MultiMonitorCapturer>());

            // Audio services
            builder.Services.AddSingleton<WasapiAudioCapturer>();
            builder.Services.AddSingleton<IAudioCapture>(sp => sp.GetRequiredService<WasapiAudioCapturer>());
            // WebRTC sound is Opus only (the panel's browser decodes it), whatever PreferredCodec says.
            builder.Services.AddSingleton<IAudioEncoder>(sp => new OpusAudioEncoder(sp.GetRequiredService<ILogger<OpusAudioEncoder>>()));

            // Mesh VPN: meshd.exe (Go + wireguard-go, ADR-004) runs as a child process with
            // this node's token, so the agent and its mesh node are one control plane node.
            builder.Services.AddHostedService(sp => new MeshdSupervisor(
                sp.GetRequiredService<IOptions<MeshConfig>>(),
                () => sp.GetRequiredService<IOptions<AgentConfig>>().Value.ControlPlaneUrl,
                new DelegateMeshTokenSource(ct => sp.GetRequiredService<ControlPlaneAuthClient>().GetAccessTokenAsync(ct)),
                sp.GetRequiredService<ILogger<MeshdSupervisor>>()));

            // Recording services
            builder.Services.AddSingleton<SessionRecorder>();
            builder.Services.AddSingleton<ISessionRecorder>(sp => sp.GetRequiredService<SessionRecorder>());
            builder.Services.AddHostedService<RecordingHostedService>();

            // Wake-on-LAN services
            builder.Services.AddSingleton<IWakeOnLanService, WakeOnLanService>();
            builder.Services.AddHostedService<WakeOnLanHostedService>();

            // Print services
            builder.Services.Configure<RemotePrintConfig>(builder.Configuration.GetSection("Agent:RemotePrint"));
            builder.Services.AddSingleton<WindowsPrintService>();
            builder.Services.AddSingleton<IPrintService>(sp => sp.GetRequiredService<WindowsPrintService>());

            builder.Services.AddHttpClient<WebRtcClient>();
            builder.Services.AddHttpClient(nameof(ControlPlaneAuthClient), c => c.Timeout = TimeSpan.FromSeconds(15));
            builder.Services.AddSingleton(sp => new ControlPlaneAuthClient(
                sp.GetRequiredService<IOptions<AgentConfig>>().Value,
                sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(ControlPlaneAuthClient)),
                sp.GetRequiredService<ILogger<ControlPlaneAuthClient>>()));
            builder.Services.AddSingleton<ICapturer, WgcCapturer>();
            builder.Services.AddSingleton<CoreIInputInjection, InputInjector>();
            builder.Services.AddSingleton<IClipboardAccess, WindowsClipboard>();
            builder.Services.AddSingleton<ClipboardSyncService>();
            builder.Services.AddSingleton<FileTransferService>();
            builder.Services.AddHostedService<SendToPipeServer>();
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
                fileTransfer: sp.GetRequiredService<FileTransferService>(),
                sessionRecorder: sp.GetRequiredService<SessionRecorder>(),
                audioCapture: sp.GetRequiredService<IAudioCapture>(),
                audioEncoder: sp.GetRequiredService<IAudioEncoder>(),
                audioConfig: sp.GetRequiredService<IOptions<AudioConfig>>().Value));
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
    /// enrollment key and connectivity before installing the service. With
    /// `--enrollment-key KEY --save`, a key that the server accepted is written to
    /// appsettings.json as Agent:EnrollmentKey.
    /// </summary>
    private static async Task<int> RegisterNodeAsync(string[] args)
    {
        // `--save` has no value: the command line provider would take the next argument
        // as its value, so it is taken out first.
        var save = args.Any(a => string.Equals(a, "--save", StringComparison.OrdinalIgnoreCase));
        args = args.Where(a => !string.Equals(a, "--save", StringComparison.OrdinalIgnoreCase)).ToArray();

        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "UzakEkran.Agent.exe");
        var appDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        var settingsPath = Path.Combine(appDirectory, "appsettings.json");
        var configuration = new ConfigurationBuilder()
            .SetBasePath(appDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables("UZEK_")
            .AddCommandLine(args)
            .Build();

        var config = new AgentConfig();
        configuration.GetSection("Agent").Bind(config);
        // `register --enrollment-key KEY` or UZEK_ENROLLMENT_KEY override the file.
        var keyFromArgs = (configuration["enrollment-key"] ?? Environment.GetEnvironmentVariable("UZEK_ENROLLMENT_KEY"))?.Trim();
        if (!string.IsNullOrEmpty(keyFromArgs))
        {
            config.EnrollmentKey = keyFromArgs;
        }
        if (save && string.IsNullOrEmpty(keyFromArgs))
        {
            Console.WriteLine("✗ --save için anahtarı da verin: register --enrollment-key ANAHTAR --save");
            return 2;
        }

        using var loggerFactory = LoggerFactory.Create(b => b.AddConsole().SetMinimumLevel(LogLevel.Warning));
        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var client = new ControlPlaneAuthClient(config, http, loggerFactory.CreateLogger<ControlPlaneAuthClient>());

        Console.WriteLine($"Control plane: {config.ControlPlaneUrl}");
        Console.WriteLine($"Node ID:       {config.NodeId}");
        Console.WriteLine($"Kayıt anahtarı: {(client.HasEnrollmentKey ? "var" : "YOK")}");
        var result = await client.RegisterAsync();
        Console.WriteLine(result.Describe());
        if (result.Status != RegistrationStatus.Success)
        {
            if (save)
            {
                Console.WriteLine("Anahtar appsettings.json'a yazılmadı (sunucu kabul etmedi).");
            }
            return 2;
        }

        if (save)
        {
            AgentSettingsFile.SetEnrollmentKey(settingsPath, keyFromArgs!);
            Console.WriteLine($"✓ Kayıt anahtarı kaydedildi: {settingsPath} (Agent:EnrollmentKey). Ajanı yeniden başlatın.");
        }
        return 0;
    }

    private static Task<int> UnregisterNodeAsync(string[] args)
    {
        // Deleting a node is a panel (user) operation: DELETE /api/v1/nodes/{id}
        // needs a signed-in user's token, which the agent does not have.
        Console.WriteLine("Cihaz kaydını silmek için panelde \"Cihaz Kaydı\" sayfasından silin.");
        Console.WriteLine("Silinen cihaz, engeli panelden kaldırılana ya da yeni bir tek kullanımlık anahtar girilene kadar yeniden kaydolamaz.");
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
               (--enrollment-key KEY overrides Agent:EnrollmentKey;
                add --save to write an accepted key to appsettings.json)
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
    private readonly AutoUpdater _updater;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly AgentConfig _config;
    private readonly ControlPlaneAuthClient _auth;
    private CancellationTokenSource? _runCts;
    private Task? _runTask;
    private readonly MultiMonitorCapturer? _multiMonitorCapturer;
    private readonly MultiMonitorConfig? _multiMonitorConfig;

    public AgentHostedService(
        ILogger<AgentHostedService> logger,
        WebRtcClient webRtcClient,
        AutoUpdater updater,
        IHostApplicationLifetime lifetime,
        Microsoft.Extensions.Options.IOptions<AgentConfig> config,
        ControlPlaneAuthClient auth,
        MultiMonitorCapturer? multiMonitorCapturer = null,
        Microsoft.Extensions.Options.IOptions<MultiMonitorConfig>? multiMonitorConfig = null)
    {
        _auth = auth;
        _multiMonitorCapturer = multiMonitorCapturer;
        _multiMonitorConfig = multiMonitorConfig?.Value;
        _logger = logger;
        _webRtcClient = webRtcClient;
        _updater = updater;
        _lifetime = lifetime;
        _config = config.Value;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting UzakEkran Agent...");
        if (_config.AboveNormalPriority)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetCurrentProcess();
                process.PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal;
                _logger.LogInformation("Process priority: AboveNormal");
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Could not raise the process priority: {Error}", ex.Message);
            }
        }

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
        if (!_auth.HasEnrollmentKey)
        {
            // Fine for a computer the server already knows; a new one is refused.
            _logger.LogInformation(
                "Agent:EnrollmentKey boş. Bu bilgisayar sunucuda kayıtlı değilse panelden alınan bir anahtar gerekir: " +
                "UzakEkran.Agent.exe register --enrollment-key ANAHTAR --save");
        }
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var result = await _auth.RegisterAsync(ct);
                if (result.Status == RegistrationStatus.Success)
                {
                    break;
                }
                _logger.LogError("Registration failed: {Description}", result.Describe());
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

            // Connect to control plane (uses the token obtained above)
            var connected = await _webRtcClient.ConnectAsync(_config.NodeId, _config.ControlPlaneUrl, ct);
            if (!connected)
            {
                _logger.LogError("Failed to connect to control plane");
                _lifetime.StopApplication();
                return;
            }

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

        _logger.LogInformation("Agent stopped");
    }
}