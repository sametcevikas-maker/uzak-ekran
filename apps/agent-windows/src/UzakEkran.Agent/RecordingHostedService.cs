using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Encode;
using UzakEkran.Agent.Network;
using UzakEkran.Agent.Synergy;
using CoreIVideoEncoder = UzakEkran.Agent.Core.Abstractions.IVideoEncoder;

namespace UzakEkran.Agent;

/// <summary>
/// Hosted service that manages session recording integrated with the agent.
/// </summary>
public sealed class RecordingHostedService : IHostedService, IDisposable
{
    private readonly ILogger<RecordingHostedService> _logger;
    private readonly RecordingConfig _config;
    private readonly ISessionRecorder _recorder;
    private readonly WebRtcClient _webRtcClient;
    private readonly CoreIVideoEncoder? _videoEncoder;
    private readonly SynergyManager? _synergyManager;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly AgentConfig _agentConfig;

    private bool _autoRecordingStarted = false;

    public RecordingHostedService(
        ILogger<RecordingHostedService> logger,
        IOptions<RecordingConfig> config,
        ISessionRecorder recorder,
        WebRtcClient webRtcClient,
        CoreIVideoEncoder? videoEncoder,
        SynergyManager? synergyManager,
        IHostApplicationLifetime lifetime,
        IOptions<AgentConfig> agentConfig)
    {
        _logger = logger;
        _config = config.Value;
        _recorder = recorder;
        _webRtcClient = webRtcClient;
        _videoEncoder = videoEncoder;
        _synergyManager = synergyManager;
        _lifetime = lifetime;
        _agentConfig = agentConfig.Value;

        // Subscribe to recorder events
        _recorder.SessionStarted += OnSessionStarted;
        _recorder.SessionStopped += OnSessionStopped;
        _recorder.RecordingError += OnRecordingError;

        // Subscribe to WebRTC events
        _webRtcClient.Connected += OnPeerConnected;
        _webRtcClient.Disconnected += OnPeerDisconnected;
        _webRtcClient.DataReceived += OnDataReceived;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Recording service started");

        // Start cleanup timer for old recordings
        if (_config.RetentionDays > 0)
        {
            _ = Task.Run(() => RunCleanupLoopAsync(cancellationToken), cancellationToken);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Recording service stopping");

        // Stop any active recording
        if (_recorder.IsRecording || _recorder.IsPaused)
        {
            await _recorder.StopAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Manually starts a recording session.
    /// </summary>
    public async Task<RecordingSession?> StartRecordingAsync(string? peerId = null)
    {
        if (_recorder.IsRecording)
        {
            _logger.LogWarning("Recording already in progress");
            return null;
        }

        var nodeId = _agentConfig.NodeId;
        var width = 1920; // Default, should come from capturer
        var height = 1080;
        var frameRate = _agentConfig.Network.TargetFrameRate;
        var bitrateKbps = _agentConfig.Network.TargetBitrateKbps;
        var videoCodec = _agentConfig.Network.PreferredCodec;

        return await _recorder.StartAsync(nodeId, width, height, frameRate, bitrateKbps, videoCodec, peerId);
    }

    /// <summary>
    /// Manually stops the current recording session.
    /// </summary>
    public async Task<RecordingSession?> StopRecordingAsync()
    {
        if (!_recorder.IsRecording && !_recorder.IsPaused)
        {
            _logger.LogWarning("No active recording to stop");
            return null;
        }

        return await _recorder.StopAsync();
    }

    /// <summary>
    /// Pauses the current recording.
    /// </summary>
    public void PauseRecording()
    {
        _recorder.Pause();
    }

    /// <summary>
    /// Resumes a paused recording.
    /// </summary>
    public void ResumeRecording()
    {
        _recorder.Resume();
    }

    private void OnSessionStarted(RecordingSession session)
    {
        _logger.LogInformation("Recording session started: {SessionId}", session.SessionId);
    }

    private void OnSessionStopped(RecordingSession session)
    {
        _logger.LogInformation("Recording session stopped: {SessionId}, Duration: {Duration}s, Frames: {Frames}",
            session.SessionId, session.DurationSeconds, session.TotalFrames);
    }

    private void OnRecordingError(string error)
    {
        _logger.LogError("Recording error: {Error}", error);
    }

    private void OnPeerConnected(string peerId)
    {
        _logger.LogInformation("Peer connected: {PeerId}", peerId);
        _recorder.RecordConnection(ConnectionAction.Connected, peerId);

        // Auto-start recording if enabled
        if (_config.AutoStart && !_autoRecordingStarted && !_recorder.IsRecording)
        {
            _autoRecordingStarted = true;
            _ = StartRecordingAsync(peerId);
        }
    }

    private void OnPeerDisconnected(string peerId)
    {
        _logger.LogInformation("Peer disconnected: {PeerId}", peerId);
        _recorder.RecordConnection(ConnectionAction.Disconnected, peerId);

        // Stop recording when peer disconnects (optional)
        // Could be configured to continue recording locally
    }

    private void OnDataReceived(string channelLabel, byte[] data)
    {
        // This is for incoming data from peer - we record outgoing events from the agent side
        // The agent's input injector and other components will call RecordXxx methods directly
    }

    private async Task RunCleanupLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromHours(6), cancellationToken);
                var deleted = _recorder.CleanupOldRecordings();
                if (deleted > 0)
                {
                    _logger.LogInformation("Cleanup removed {Count} old recordings", deleted);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in cleanup loop");
            }
        }
    }

    public void Dispose()
    {
        _recorder.SessionStarted -= OnSessionStarted;
        _recorder.SessionStopped -= OnSessionStopped;
        _recorder.RecordingError -= OnRecordingError;

        _webRtcClient.Connected -= OnPeerConnected;
        _webRtcClient.Disconnected -= OnPeerDisconnected;
        _webRtcClient.DataReceived -= OnDataReceived;
    }
}