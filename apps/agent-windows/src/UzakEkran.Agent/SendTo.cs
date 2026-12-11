using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using UzakEkran.Agent.FileTransfer;

namespace UzakEkran.Agent;

/// <summary>
/// Roadmap 4.3: Explorer's "Send to" menu and a right-click verb start
/// "UzakEkran.Agent.exe send-to FILE...". That short-lived process hands the paths
/// to the running agent over a local named pipe; the agent offers the files to the
/// connected panel, whose user accepts or declines them.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class SendToPipeServer : BackgroundService
{
    private readonly ILogger<SendToPipeServer> _logger;
    private readonly FileTransferService _files;

    public SendToPipeServer(ILogger<SendToPipeServer> logger, FileTransferService files)
    {
        _logger = logger;
        _files = files;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The agent may run as a service (LocalSystem) while Explorer runs as the
        // signed-in user, so any interactive user may connect; files still need the
        // panel user's approval.
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));

        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(
                    SendToRequest.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
                await pipe.WaitForConnectionAsync(stoppingToken);
                var connected = pipe;
                pipe = null;
                _ = Task.Run(() => ServeAsync(connected, stoppingToken), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Send-to pipe failed; retrying");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ContinueWith(_ => { });
            }
            finally
            {
                pipe?.Dispose();
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var owned = pipe;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
        var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        try
        {
            var paths = await SendToRequest.ReadAsync(reader, timeout.Token);
            if (paths == null)
            {
                await writer.WriteLineAsync("ERR Geçersiz istek");
                return;
            }
            var offered = 0;
            var errors = new List<string>();
            foreach (var path in SendToRequest.ExpandFolders(paths))
            {
                try
                {
                    _files.SendFile(path);
                    offered++;
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
                }
            }
            _logger.LogInformation("Send to: {Count} file(s) offered to the panel", offered);
            await writer.WriteLineAsync(errors.Count == 0 ? $"OK {offered}" : $"ERR {string.Join("; ", errors)}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Send-to request failed");
        }
    }
}

/// <summary>Installs and removes the Explorer entries, and implements the send-to command.</summary>
[SupportedOSPlatform("windows")]
internal static class SendToShell
{
    private const string MenuText = "Uzak Ekran paneline gönder";
    private const string VerbKey = @"Software\Classes\*\shell\UzakEkranSendTo";
    private const string FolderVerbKey = @"Software\Classes\Directory\shell\UzakEkranSendTo";

    private static string ShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), MenuText + ".lnk");

    private static string ExePath =>
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "UzakEkran.Agent.exe");

    /// <summary>Command line for the right-click verb ("%1" is the clicked item).</summary>
    internal static string VerbCommand(string exe) => $"\"{exe}\" send-to \"%1\"";

    /// <summary>
    /// Adds "Send to → Uzak Ekran paneline gönder" and a right-click verb for the
    /// current user. Idempotent; refreshes the target when the EXE moved.
    /// </summary>
    public static void Install()
    {
        var exe = ExePath;
        CreateShortcut(ShortcutPath, exe, "send-to", MenuText);
        foreach (var key in new[] { VerbKey, FolderVerbKey })
        {
            using var verb = Registry.CurrentUser.CreateSubKey(key);
            verb.SetValue("", MenuText);
            verb.SetValue("Icon", $"\"{exe}\",0");
            // One process per selected item; each hands its path to the running agent.
            verb.SetValue("MultiSelectModel", "Player");
            using var command = verb.CreateSubKey("command");
            command.SetValue("", VerbCommand(exe));
        }
    }

    /// <summary>Removes what <see cref="Install"/> added.</summary>
    public static void Uninstall()
    {
        try { File.Delete(ShortcutPath); } catch (IOException) { }
        Registry.CurrentUser.DeleteSubKeyTree(VerbKey, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(FolderVerbKey, throwOnMissingSubKey: false);
    }

    private static void CreateShortcut(string path, string target, string arguments, string description)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell yok");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = target;
            link.Arguments = arguments;
            link.Description = description;
            link.IconLocation = target + ",0";
            link.WorkingDirectory = Path.GetDirectoryName(target);
            link.Save();
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }

    /// <summary>
    /// The "send-to" command: passes the paths to the running agent. Shows a message
    /// box on failure, since Explorer starts it without a console.
    /// </summary>
    public static async Task<int> SendAsync(string[] paths)
    {
        if (paths.Length == 0)
        {
            Notify("Gönderilecek dosya seçilmedi.", error: true);
            return 1;
        }
        try
        {
            await using var pipe = new NamedPipeClientStream(".", SendToRequest.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(3000);
            var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
            await writer.WriteAsync(SendToRequest.Encode(paths.Select(Path.GetFullPath)));
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
            var reply = await reader.ReadLineAsync() ?? "ERR Ajan yanıt vermedi";
            if (reply.StartsWith("OK", StringComparison.Ordinal)) return 0;
            Notify(reply.Length > 4 ? reply[4..] : reply, error: true);
            return 1;
        }
        catch (TimeoutException)
        {
            Notify("Uzak Ekran ajanı çalışmıyor. Ajanı başlatıp tekrar deneyin.", error: true);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify($"Dosyalar ajana iletilemedi: {ex.Message}", error: true);
            return 1;
        }
    }

    private static void Notify(string message, bool error)
    {
        if (Environment.UserInteractive)
        {
            System.Windows.Forms.MessageBox.Show(message, "Uzak Ekran", System.Windows.Forms.MessageBoxButtons.OK,
                error ? System.Windows.Forms.MessageBoxIcon.Warning : System.Windows.Forms.MessageBoxIcon.Information);
        }
        else
        {
            Console.Error.WriteLine(message);
        }
    }
}
