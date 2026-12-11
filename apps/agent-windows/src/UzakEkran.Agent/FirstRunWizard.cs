using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent;

/// <summary>
/// First-run setup wizard for UzakEkran Agent (fully automatic)
/// </summary>
internal sealed class FirstRunWizard
{
    private readonly string _appDirectory;
    private readonly string _configPath;
    private readonly ILogger _logger;

    public FirstRunWizard(string appDirectory, ILogger logger)
    {
        _appDirectory = appDirectory;
        _configPath = Path.Combine(appDirectory, "appsettings.json");
        _logger = logger;
    }

    /// <summary>
    /// Checks if first-run setup is needed
    /// </summary>
    public bool IsFirstRun()
    {
        if (!File.Exists(_configPath))
            return true;

        try
        {
            var json = File.ReadAllText(_configPath);
            using var doc = JsonDocument.Parse(json);

            // Config is under "Agent" section
            if (!doc.RootElement.TryGetProperty("Agent", out var agentElement))
                return true;

            var config = JsonSerializer.Deserialize<AgentConfig>(agentElement.GetRawText(), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            return config == null ||
                   string.IsNullOrWhiteSpace(config.ControlPlaneUrl) ||
                   string.IsNullOrWhiteSpace(config.PrivateKey) ||
                   string.IsNullOrWhiteSpace(config.PublicKey);
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// Runs the first-run setup wizard (fully automatic)
    /// </summary>
    public async Task<bool> RunAsync()
    {
        try
        {
            _logger.LogInformation("Starting fully automatic first-run setup...");

            Console.WriteLine("╔═══════════════════════════════════════════════════════════════╗");
            Console.WriteLine("║        UzakEkran Agent - Otomatik Kurulum Başlıyor             ║");
            Console.WriteLine("╚═══════════════════════════════════════════════════════════════╝");
            Console.WriteLine();

            // Show console wizard (fully automatic)
            var config = ShowWizard();
            if (config == null)
            {
                _logger.LogWarning("Setup wizard cancelled by user");
                return false;
            }

            // Save configuration
            await SaveConfigAsync(config);
            _logger.LogInformation("Configuration saved to {Path}", _configPath);

            // Add Windows Defender exclusion (requires admin)
            await AddDefenderExclusionAsync();

            // Install as Windows Service (optional)
            await OfferServiceInstallAsync();

            _logger.LogInformation("First-run setup completed successfully");
            Console.WriteLine();
            Console.WriteLine("╔══════════════════════════════════════════════════════════════╗");
            Console.WriteLine("║              KURULUM TAMAMLANDI! 🎉                           ║");
            Console.WriteLine("║  Agent arka planda çalışıyor. Panelden bağlanabilirsiniz.    ║");
            Console.WriteLine("╚══════════════════════════════════════════════════════════════╝");
            Console.WriteLine();

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "First-run wizard failed");
            Console.Error.WriteLine($"Setup failed: {ex.Message}");
            return false;
        }
    }

    private AgentConfig? ShowWizard()
    {
        Console.WriteLine();
        Console.WriteLine("╔═══════════════════════════════════════════════════════════════╗");
        Console.WriteLine("║          UzakEkran Agent - Otomatik Kurulum                   ║");
        Console.WriteLine("╚═══════════════════════════════════════════════════════════════╝");
        Console.WriteLine();

        // Node ID - auto-generate
        string nodeId = $"PC{Environment.MachineName}-{Guid.NewGuid().ToString()[..8]}";
        Console.WriteLine($"📋 Node ID (otomatik): {nodeId}");

        // Control Plane URL - UZEK_CONTROL_PLANE_URL, else the default Tailscale IP for PC1
        string controlPlaneUrl = Environment.GetEnvironmentVariable("UZEK_CONTROL_PLANE_URL") is { Length: > 0 } envUrl
            ? envUrl.TrimEnd('/')
            : "http://100.79.207.62:8080";
        Console.WriteLine($"🌐 Control Plane URL: {controlPlaneUrl}");

        // Enrollment key - needed when the server sets UZEK_ENROLLMENT_KEY.
        // Taken from the environment, else asked once when a console is attached.
        string enrollmentKey = Environment.GetEnvironmentVariable("UZEK_ENROLLMENT_KEY") ?? string.Empty;
        if (string.IsNullOrEmpty(enrollmentKey) && Environment.UserInteractive && !Console.IsInputRedirected)
        {
            Console.Write("🔑 Kayıt anahtarı (sunucuda UZEK_ENROLLMENT_KEY ayarlıysa girin, yoksa Enter): ");
            enrollmentKey = (Console.ReadLine() ?? string.Empty).Trim();
        }
        Console.WriteLine(string.IsNullOrEmpty(enrollmentKey) ? "🔑 Kayıt anahtarı: yok" : "🔑 Kayıt anahtarı: ayarlandı");

        // Keys - auto-generate ECDSA P-256
        Console.WriteLine();
        Console.WriteLine("🔐 Anahtar çifti oluşturuluyor (ECDSA P-256)...");

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string privateKey = Convert.ToBase64String(ecdsa.ExportECPrivateKey());
        string publicKey = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());

        Console.WriteLine("Anahtar çifti oluşturuldu (ECDSA P-256):");
        Console.WriteLine("  Private Key: (appsettings.json içinde saklanır, paylaşmayın)");
        Console.WriteLine($"  Public Key:  {publicKey[..20]}...");
        Console.WriteLine();

        Console.WriteLine("✓ Yapılandırma hazır. Kaydediliyor...");

        return new AgentConfig
        {
            NodeId = nodeId,
            ControlPlaneUrl = controlPlaneUrl,
            EnrollmentKey = enrollmentKey,
            PrivateKey = privateKey,
            PublicKey = publicKey,
            Capture = new CaptureConfig(),
            Input = new InputConfig(),
            Network = new NetworkConfig(),
            Updater = new UpdaterConfig(),
            Logging = new LoggingConfig()
        };
    }

    private async Task SaveConfigAsync(AgentConfig config)
    {
        // Generate keys if not provided
        if (string.IsNullOrWhiteSpace(config.PrivateKey) || string.IsNullOrWhiteSpace(config.PublicKey))
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            config.PrivateKey = Convert.ToBase64String(ecdsa.ExportECPrivateKey());
            config.PublicKey = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());

            Console.WriteLine("🔐 Anahtar çifti oluşturuldu (ECDSA P-256):");
            Console.WriteLine("  Private Key: (appsettings.json içinde saklanır, paylaşmayın)");
            Console.WriteLine($"  Public Key:  {config.PublicKey[..20]}...");
            Console.WriteLine();
        }

        // Wrap in "Agent" object with EXACT casing "Agent" for GetSection("Agent")
        // Use PascalCase for properties to match AgentConfig class
        var wrapper = new Dictionary<string, object> { ["Agent"] = config };
        var json = JsonSerializer.Serialize(wrapper, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, // This applies to properties inside AgentConfig
            DictionaryKeyPolicy = null // Keep "Agent" key as-is
        });

        // Fix: Manually ensure "Agent" key stays PascalCase
        var jsonFixed = json.Replace("\"agent\":", "\"Agent\":");
        await File.WriteAllTextAsync(_configPath, jsonFixed);
        Console.WriteLine($"✓ Yapılandırma kaydedildi: {_configPath}");
    }

    private async Task AddDefenderExclusionAsync()
    {
        try
        {
            var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "UzakEkran.Agent.exe");

            Console.WriteLine("🛡️ Windows Defender hariç tutma listesi ekleniyor...");

            var checkPsi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-Command \"Get-MpPreference | Select-Object -ExpandProperty ExclusionPath | Where-Object { $_ -like '*UzakEkran.Agent*' }\"",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            var checkProc = Process.Start(checkPsi);
            if (checkProc == null)
            {
                Console.WriteLine("⚠ PowerShell başlatılamadı");
                return;
            }

            checkProc.WaitForExit();
            var output = checkProc.StandardOutput.ReadToEnd() ?? string.Empty;

            if (output.Contains("UzakEkran.Agent.exe"))
            {
                Console.WriteLine("✓ Windows Defender hariç tutma zaten mevcut");
                return;
            }

            Console.WriteLine("🔐 Yönetici izni ile Defender hariç tutma ekleniyor...");
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-Command \"Add-MpPreference -ExclusionPath '{Environment.ProcessPath}'\"",
                Verb = "runas",
                UseShellExecute = true
            };

            var proc = Process.Start(psi);
            if (proc != null)
            {
                await proc.WaitForExitAsync();
            }
            Console.WriteLine("✓ Windows Defender hariç tutma eklendi");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"⚠ Defender hariç tutma eklenemedi (yönetici ile elle ekleyin): {ex.Message}");
        }
    }

    private Task OfferServiceInstallAsync()
    {
        Console.WriteLine();
        Console.Write("⚙️ UzakEkran Agent'ı Windows Servisi olarak kurmak ister misiniz? (Otomatik başlatma, yönetici gerekir) (E/h): ");
        var result = Console.ReadLine()?.Trim().ToLower();

        if (result == "e" || result == "evet")
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = $"create \"UzakEkran Agent\" binPath= \"\\\"{Environment.ProcessPath}\\\" --service\" start= auto DisplayName= \"UzakEkran Remote Desktop Agent\"",
                    Verb = "runas",
                    UseShellExecute = true
                };
                Process.Start(psi)?.WaitForExit();

                var psiDesc = new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = "description \"UzakEkran Agent\" \"UzakEkran Remote Desktop Agent - Provides remote desktop access via mesh VPN\"",
                    Verb = "runas",
                    UseShellExecute = true
                };
                Process.Start(psiDesc)?.WaitForExit();

                var psiFailure = new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = "failure \"UzakEkran Agent\" reset= 86400 actions= restart/5000/restart/10000/restart/60000",
                    Verb = "runas",
                    UseShellExecute = true
                };
                Process.Start(psiFailure)?.WaitForExit();

                Console.WriteLine("✓ Windows Servisi kuruldu!");
                Console.WriteLine("  Başlatmak için: UzakEkran.Agent.exe start");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠ Servis kurulamadı (yönetici ile elle kurun): {ex.Message}");
            }
        }

        return Task.CompletedTask;
    }
}