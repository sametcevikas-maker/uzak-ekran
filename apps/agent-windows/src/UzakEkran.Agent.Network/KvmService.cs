using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Input.Clipboard;
using UzakEkran.Agent.Synergy;

namespace UzakEkran.Agent.Network;

/// <summary>
/// One mouse and keyboard for the computers that stand beside each other (docs/adr/021):
/// ties the control plane's desk, the connections and this computer's devices together. What
/// is copied on one of them can be pasted on the others.
/// </summary>
public sealed class KvmService : IHostedService, IDisposable
{
    private readonly IKvmComputer _computer;
    private readonly KvmLinks _links;
    private readonly KvmController _controller;
    private readonly bool _canInject;
    private readonly ILogger<KvmService> _logger;
    private readonly Func<bool> _inRemoteDesktop;
    private readonly ClipboardSyncService? _clipboard;
    /// <summary>What has arrived so far of each computer's large copy.</summary>
    private readonly ConcurrentDictionary<string, ClipboardChunkAssembler> _arriving = new();
    private readonly object _infoLock = new();
    private Timer? _timer;
    private ScreenMap _screens = ScreenMap.Empty;
    private string? _toldInfo;
    private bool _looking;

    /// <summary>Does nothing until it is started and told of a desk.</summary>
    public KvmService(IKvmComputer computer, IInputInjection input, IOptions<NetworkConfig> network, IOptions<InputConfig> inputConfig,
        ILoggerFactory loggers, Func<bool>? inRemoteDesktop = null, ClipboardSyncService? clipboard = null)
    {
        _computer = computer;
        _canInject = inputConfig.Value.EnableInjection;
        _logger = loggers.CreateLogger<KvmService>();
        _inRemoteDesktop = inRemoteDesktop ?? ConsoleReturn.InRemoteDesktop;
        _links = new KvmLinks(network.Value, loggers.CreateLogger<KvmLinks>());
        _controller = new KvmController(computer, input, _links, loggers.CreateLogger<KvmController>());
        // These come from the keyboard hook and the connections, which must not wait.
        _controller.PausedChanged += () => ThreadPool.QueueUserWorkItem(_ => TellIfChanged());
        _links.Opened += _ => ThreadPool.QueueUserWorkItem(_ => TellIfChanged());
        _links.Closed += _ => ThreadPool.QueueUserWorkItem(_ => TellIfChanged());
        _links.SignalReady += (to, payload) => SignalReady?.Invoke(to, payload);
        _clipboard = clipboard;
        if (clipboard == null) return;
        clipboard.Copied += OnCopied;
        _links.Shared += OnShared;
        _links.Opened += _ => clipboard.PeerJoined();
        _controller.PausedChanged += clipboard.PeerJoined;
        _links.Closed += id => _arriving.TryRemove(id, out _);
    }

    /// <summary>Raised when the control plane must be told <see cref="Info"/> again.</summary>
    public event Action? InfoChanged;

    /// <summary>Raised with a "kvm-signal" payload for a computer.</summary>
    public event Action<string, JsonElement>? SignalReady;

    /// <summary>The "kvm-info" message: this computer's monitors, and what the panel shows of it.</summary>
    public object Info()
    {
        var info = Message();
        lock (_infoLock) _toldInfo = JsonSerializer.Serialize(info);
        return info;
    }

    /// <summary>Takes a "kvm-desk" payload.</summary>
    public void SetDesk(JsonElement payload)
    {
        var desk = KvmDesk.Parse(payload);
        _logger.LogInformation("Shared mouse: {Count} other computers on the desk", desk.Others.Count());
        _controller.SetDesk(desk);
        _links.SetDesk(desk);
        _computer.Listen(desk.Others.Any() ? _controller : null);
    }

    /// <summary>Takes a "kvm-signal" payload of another computer.</summary>
    public void Signal(string from, JsonElement payload) => _links.Signal(from, payload);

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        Look();
        _timer = new Timer(_ => Look(), null, 500, 500);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _timer?.Dispose();
        if (_clipboard != null) _clipboard.Copied -= OnCopied;
        _computer.Listen(null);
        _links.Dispose();
    }

    private void OnCopied(IReadOnlyList<byte[]> messages)
    {
        // What is still arriving is older than this and must not replace it.
        _arriving.Clear();
        if (!_controller.Paused) _links.Share(messages);
    }

    private void OnShared(string from, byte[] message)
    {
        if (_controller.Paused || message[0] is not (ClipboardSyncProtocol.SyncMessageType or ClipboardSyncProtocol.ChunkMessageType)) return;
        try
        {
            _clipboard!.HandleMessage(message[0], message.AsSpan(1), _arriving.GetOrAdd(from, _ => _clipboard.NewAssembler()));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not take what was copied on {Computer}", from);
        }
    }

    private object Message()
    {
        ScreenMap screens;
        lock (_infoLock) screens = _screens;
        return new
        {
            type = "kvm-info",
            screens = screens.Screens.Select(s => new { x = s.X, y = s.Y, width = s.Width, height = s.Height, primary = s.Primary }),
            paused = _controller.Paused,
            linked = _links.Linked,
        };
    }

    private void TellIfChanged()
    {
        var info = JsonSerializer.Serialize(Message());
        lock (_infoLock)
        {
            // Nothing was told yet: the control plane is told once this computer joins it.
            if (_toldInfo == null || info == _toldInfo) return;
            _toldInfo = info;
        }
        InfoChanged?.Invoke();
    }

    private void Look()
    {
        lock (_infoLock)
        {
            if (_looking) return;
            _looking = true;
        }
        try
        {
            var (usable, screens) = _computer.Look();
            lock (_infoLock)
            {
                if (screens.Any) _screens = screens;
                screens = _screens;
            }
            // Someone who is in over Remote Desktop has the mouse of the computer in front of them.
            _controller.SetComputer(usable && _canInject && !_inRemoteDesktop(), screens);
            TellIfChanged();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read this computer's monitors");
        }
        finally
        {
            lock (_infoLock) _looking = false;
        }
    }
}
