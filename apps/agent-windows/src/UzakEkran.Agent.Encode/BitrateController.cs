using System;
using Microsoft.Extensions.Logging;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Adaptive bitrate controller for video encoding.
/// Implements TFRC-style congestion control and reacts to RTCP feedback (REMB, transport-cc).
/// </summary>
public sealed class BitrateController
{
    private readonly ILogger _logger;
    private readonly BitrateControllerConfig _config;

    private int _currentBitrateKbps;
    private int _minBitrateKbps;
    private int _maxBitrateKbps;

    // Congestion control state
    private double _estimatedBandwidthKbps;
    private double _rttMs;
    private double _lossRate;
    private int _consecutiveLossEvents;
    private int _consecutiveGoodEvents;

    // State machine
    private BitrateState _state = BitrateState.Startup;
    private DateTime _lastUpdate = DateTime.UtcNow;
    private DateTime _stateEnterTime = DateTime.UtcNow;

    // REMB (Receiver Estimated Maximum Bitrate)
    private long? _rembBps;

    public int CurrentBitrateKbps => _currentBitrateKbps;
    public BitrateState State => _state;

    public BitrateController(ILogger logger, BitrateControllerConfig config)
    {
        _logger = logger;
        _config = config;

        _currentBitrateKbps = config.StartBitrateKbps;
        _minBitrateKbps = config.MinBitrateKbps;
        _maxBitrateKbps = config.MaxBitrateKbps;
        _estimatedBandwidthKbps = config.StartBitrateKbps;
    }

    /// <summary>
    /// Updates the controller with RTCP feedback.
    /// </summary>
    public void OnRtcpFeedback(RtcpFeedback feedback)
    {
        var now = DateTime.UtcNow;
        var deltaMs = (now - _lastUpdate).TotalMilliseconds;
        _lastUpdate = now;

        if (feedback.RembBps.HasValue)
        {
            _rembBps = feedback.RembBps.Value;
            _estimatedBandwidthKbps = _rembBps.Value / 1000.0;
            _logger.LogDebug("REMB received: {RembKbps} kbps", _estimatedBandwidthKbps);
        }

        if (feedback.FractionLost.HasValue)
        {
            _lossRate = feedback.FractionLost.Value / 255.0;
            if (_lossRate > 0.01) // > 1% loss
            {
                _consecutiveLossEvents++;
                _consecutiveGoodEvents = 0;
            }
            else
            {
                _consecutiveGoodEvents++;
                _consecutiveLossEvents = 0;
            }
        }

        if (feedback.RttMs.HasValue)
        {
            _rttMs = feedback.RttMs.Value;
        }

        UpdateStateMachine();
    }

    /// <summary>
    /// Updates the controller with transport-wide congestion control feedback.
    /// </summary>
    public void OnTransportFeedback(TransportFeedback feedback)
    {
        // Process packet arrival times and ECN marks
        // This is a simplified implementation
        OnRtcpFeedback(new RtcpFeedback
        {
            FractionLost = feedback.FractionLost,
            RttMs = feedback.RttMs,
            RembBps = feedback.RembBps
        });
    }

    /// <summary>
    /// Gets the current target bitrate based on network conditions.
    /// </summary>
    public int GetTargetBitrateKbps()
    {
        var target = _state switch
        {
            BitrateState.Startup => _maxBitrateKbps, // Aggressive in startup
            BitrateState.Drain => Math.Max(_minBitrateKbps, (int)(_estimatedBandwidthKbps * 0.8)),
            BitrateState.ProbeBW => (int)(_estimatedBandwidthKbps * 0.95),
            BitrateState.ProbeRTT => Math.Max(_minBitrateKbps, (int)(_estimatedBandwidthKbps * 0.5)),
            _ => (int)_estimatedBandwidthKbps
        };

        // Clamp to configured limits
        target = Math.Clamp(target, _minBitrateKbps, _maxBitrateKbps);

        // Smooth changes (max 20% per update)
        var maxChange = _currentBitrateKbps * 0.2;
        if (target > _currentBitrateKbps + maxChange)
            target = (int)(_currentBitrateKbps + maxChange);
        else if (target < _currentBitrateKbps - maxChange)
            target = (int)(_currentBitrateKbps - maxChange);

        _currentBitrateKbps = target;
        return _currentBitrateKbps;
    }

    private void UpdateStateMachine()
    {
        var timeInState = DateTime.UtcNow - _stateEnterTime;

        switch (_state)
        {
            case BitrateState.Startup:
                // Stay in startup until we see loss or RTT increase
                if (_lossRate > 0.02 || _rttMs > 100)
                {
                    TransitionTo(BitrateState.Drain);
                }
                else if (timeInState > TimeSpan.FromSeconds(5))
                {
                    TransitionTo(BitrateState.ProbeBW);
                }
                break;

            case BitrateState.Drain:
                // Drain queue, then probe bandwidth
                if (_lossRate < 0.01 && _rttMs < 50)
                {
                    TransitionTo(BitrateState.ProbeBW);
                }
                break;

            case BitrateState.ProbeBW:
                // Normal operation - probe for available bandwidth
                if (_lossRate > 0.05 || _rttMs > 200)
                {
                    TransitionTo(BitrateState.ProbeRTT);
                }
                else if (_consecutiveGoodEvents > 20)
                {
                    // Try to increase bandwidth estimate
                    _estimatedBandwidthKbps *= 1.05;
                }
                break;

            case BitrateState.ProbeRTT:
                // Reduce sending rate to measure minimum RTT
                if (timeInState > TimeSpan.FromSeconds(10) || _rttMs < 50)
                {
                    TransitionTo(BitrateState.ProbeBW);
                }
                break;
        }
    }

    private void TransitionTo(BitrateState newState)
    {
        if (_state != newState)
        {
            _logger.LogInformation("Bitrate controller state: {OldState} -> {NewState}", _state, newState);
            _state = newState;
            _stateEnterTime = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Forces a bitrate update (e.g., on config change).
    /// </summary>
    public void ForceUpdate(int minKbps, int maxKbps)
    {
        _minBitrateKbps = minKbps;
        _maxBitrateKbps = maxKbps;
        _currentBitrateKbps = Math.Clamp(_currentBitrateKbps, minKbps, maxKbps);
    }
}

/// <summary>
/// Bitrate controller configuration.
/// </summary>
public class BitrateControllerConfig
{
    public int StartBitrateKbps { get; set; } = 2000;
    public int MinBitrateKbps { get; set; } = 500;
    public int MaxBitrateKbps { get; set; } = 30000;
}

/// <summary>
/// Bitrate controller state machine states.
/// </summary>
public enum BitrateState
{
    /// <summary>
    /// Initial startup phase - aggressive bandwidth probing.
    /// </summary>
    Startup,

    /// <summary>
    /// Draining queue after detecting congestion.
    /// </summary>
    Drain,

    /// <summary>
    /// Normal operation - probing for available bandwidth.
    /// </summary>
    ProbeBW,

    /// <summary>
    /// Reduced rate to measure minimum RTT.
    /// </summary>
    ProbeRTT
}

/// <summary>
/// RTCP feedback from receiver.
/// </summary>
public class RtcpFeedback
{
    public double? FractionLost { get; set; }
    public double? RttMs { get; set; }
    public long? RembBps { get; set; }
}

/// <summary>
/// Transport-wide congestion control feedback.
/// </summary>
public class TransportFeedback
{
    public double? FractionLost { get; set; }
    public double? RttMs { get; set; }
    public long? RembBps { get; set; }
    public PacketFeedback[]? Packets { get; set; }
}

/// <summary>
/// Per-packet feedback for transport-wide CC.
/// </summary>
public class PacketFeedback
{
    public uint SequenceNumber { get; set; }
    public long SendTimeMs { get; set; }
    public long ReceiveTimeMs { get; set; }
    public bool EcnMarked { get; set; }
}