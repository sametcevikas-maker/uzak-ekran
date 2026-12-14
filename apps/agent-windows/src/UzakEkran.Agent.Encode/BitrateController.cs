using System;
using Microsoft.Extensions.Logging;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Adaptive bitrate controller for video encoding: a simple loss-based controller in the
/// spirit of the loss-based part of Google Congestion Control.
/// <para>
/// The configured start bitrate is also the ceiling: the controller only lowers the
/// bitrate when the receiver reports loss and climbs back to the start value. Without
/// receiver feedback it never changes the bitrate. (Before 14 Dec 2026 a controller
/// without feedback climbed to its maximum, 30 Mbps, in every session.)
/// </para>
/// <list type="bullet">
/// <item>Loss above 10%: rate × (1 − 0.5 × loss), at most once a second.</item>
/// <item>Loss 2-10%: hold.</item>
/// <item>Loss below 2%: up by at most 8% a second, measured by time, so it does not
/// matter how often <see cref="GetTargetBitrateKbps"/> is called.</item>
/// <item>REMB caps the rate at once.</item>
/// <item>Feedback older than 5 s: hold. No feedback for 30 s (session over, or the
/// RTCP path is broken): back to the start bitrate.</item>
/// </list>
/// Thread safe: feedback and target queries may come from different threads.
/// </summary>
public sealed class BitrateController
{
    private const double HighLoss = 0.10;
    private const double LowLoss = 0.02;
    private const double IncreasePerSecond = 0.08;
    private static readonly TimeSpan DecreaseInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromSeconds(30);

    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _sync = new();
    private readonly int _startKbps;

    private int _minKbps;
    private int _ceilingKbps;
    private double _rateKbps;
    private int _currentKbps;
    private int _loggedKbps;

    private DateTimeOffset? _lastFeedback;
    private DateTimeOffset? _lastDecrease;
    private DateTimeOffset _lastQuery;
    private double _lossRate;
    private double? _rttMs;
    private double? _rembKbps;
    private BitrateState _state = BitrateState.Startup;

    /// <summary>The bitrate returned by the last <see cref="GetTargetBitrateKbps"/> call.</summary>
    public int CurrentBitrateKbps { get { lock (_sync) return _currentKbps; } }

    /// <summary>What the controller is doing; see <see cref="BitrateState"/>.</summary>
    public BitrateState State { get { lock (_sync) return _state; } }

    /// <summary>Creates a controller that reads the system clock.</summary>
    public BitrateController(ILogger logger, BitrateControllerConfig config)
        : this(logger, config, null)
    {
    }

    /// <summary>Creates a controller; <paramref name="time"/> is for tests.</summary>
    /// <exception cref="ArgumentException">The minimum is not positive or is above the maximum.</exception>
    public BitrateController(ILogger logger, BitrateControllerConfig config, TimeProvider? time)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(config);
        _logger = logger;
        _time = time ?? TimeProvider.System;
        Validate(config.MinBitrateKbps, config.MaxBitrateKbps);

        _minKbps = config.MinBitrateKbps;
        _startKbps = Math.Clamp(config.StartBitrateKbps, config.MinBitrateKbps, config.MaxBitrateKbps);
        _ceilingKbps = _startKbps;
        _rateKbps = _startKbps;
        _currentKbps = _startKbps;
        _loggedKbps = _startKbps;
        _lastQuery = _time.GetUtcNow();
    }

    /// <summary>
    /// Takes an RTCP receiver report (fraction lost 0-255 as in RTCP, RTT) and/or REMB.
    /// </summary>
    public void OnRtcpFeedback(RtcpFeedback feedback)
    {
        ArgumentNullException.ThrowIfNull(feedback);
        lock (_sync)
        {
            var now = _time.GetUtcNow();
            var any = false;

            if (feedback.RembBps is long remb && remb > 0)
            {
                _rembKbps = remb / 1000.0;
                any = true;
            }

            if (feedback.RttMs is double rtt && double.IsFinite(rtt) && rtt >= 0)
            {
                _rttMs = rtt;
            }

            if (feedback.FractionLost is double lost && double.IsFinite(lost))
            {
                _lossRate = Math.Clamp(lost, 0, 255) / 255.0;
                any = true;
                if (_lossRate > HighLoss && (_lastDecrease is null || now - _lastDecrease.Value >= DecreaseInterval))
                {
                    _rateKbps *= 1 - 0.5 * _lossRate;
                    _lastDecrease = now;
                    _state = BitrateState.Drain;
                }
            }

            if (!any) return;
            _lastFeedback = now;
            ApplyLimits();
        }
    }

    /// <summary>
    /// Takes transport-wide feedback. Only its loss, RTT and REMB fields are used.
    /// </summary>
    public void OnTransportFeedback(TransportFeedback feedback)
    {
        ArgumentNullException.ThrowIfNull(feedback);
        OnRtcpFeedback(new RtcpFeedback
        {
            FractionLost = feedback.FractionLost,
            RttMs = feedback.RttMs,
            RembBps = feedback.RembBps
        });
    }

    /// <summary>
    /// Returns the bitrate the encoder should use now and moves the estimate on by the
    /// time passed since the previous call.
    /// </summary>
    public int GetTargetBitrateKbps()
    {
        lock (_sync)
        {
            var now = _time.GetUtcNow();
            var elapsed = now - _lastQuery;
            _lastQuery = now;
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            if (elapsed > StaleAfter) elapsed = StaleAfter;

            if (_lastFeedback is null || now - _lastFeedback.Value > ForgetAfter)
            {
                if (_lastFeedback is not null)
                {
                    _logger.LogInformation("ABR: no receiver feedback for {Seconds}s, back to {Bitrate}kbps",
                        (int)ForgetAfter.TotalSeconds, _ceilingKbps);
                }
                ForgetFeedback();
                _state = BitrateState.Startup;
            }
            else if (now - _lastFeedback.Value > StaleAfter || _lossRate >= LowLoss)
            {
                if (_lossRate <= HighLoss || now - _lastFeedback.Value > StaleAfter)
                {
                    _state = BitrateState.ProbeRTT;
                }
            }
            else
            {
                _rateKbps *= Math.Pow(1 + IncreasePerSecond, elapsed.TotalSeconds);
                _state = BitrateState.ProbeBW;
            }

            ApplyLimits();
            _currentKbps = (int)Math.Round(_rateKbps);
            if (Math.Abs(_currentKbps - _loggedKbps) > _loggedKbps * 0.1)
            {
                _logger.LogInformation("ABR: target {Old} -> {New}kbps (loss {Loss:P0}, RTT {Rtt}ms, {State})",
                    _loggedKbps, _currentKbps, _lossRate, _rttMs is double r ? (double?)Math.Round(r) : null, _state);
                _loggedKbps = _currentKbps;
            }
            return _currentKbps;
        }
    }

    /// <summary>
    /// Forgets all feedback and returns to the start bitrate, for a new session.
    /// </summary>
    public void Reset()
    {
        lock (_sync)
        {
            ForgetFeedback();
            _state = BitrateState.Startup;
            _currentKbps = (int)Math.Round(_rateKbps);
            _loggedKbps = _currentKbps;
            _lastQuery = _time.GetUtcNow();
        }
    }

    /// <summary>
    /// Changes the limits (e.g., on config change). The ceiling stays at or below the
    /// start bitrate.
    /// </summary>
    /// <exception cref="ArgumentException">The minimum is not positive or is above the maximum.</exception>
    public void ForceUpdate(int minKbps, int maxKbps)
    {
        Validate(minKbps, maxKbps);
        lock (_sync)
        {
            _minKbps = minKbps;
            _ceilingKbps = Math.Clamp(_startKbps, minKbps, maxKbps);
            ApplyLimits();
            _currentKbps = (int)Math.Round(_rateKbps);
        }
    }

    private void ForgetFeedback()
    {
        _lastFeedback = null;
        _lastDecrease = null;
        _lossRate = 0;
        _rttMs = null;
        _rembKbps = null;
        _rateKbps = _ceilingKbps;
    }

    private void ApplyLimits()
    {
        var upper = _ceilingKbps;
        if (_rembKbps is double remb && remb < upper) upper = (int)Math.Max(remb, 1);
        _rateKbps = Math.Clamp(_rateKbps, Math.Min(_minKbps, upper), upper);
        _rateKbps = Math.Max(_rateKbps, _minKbps);
    }

    private static void Validate(int minKbps, int maxKbps)
    {
        if (minKbps <= 0) throw new ArgumentException("Minimum bitrate must be positive.", nameof(minKbps));
        if (minKbps > maxKbps) throw new ArgumentException("Minimum bitrate is above the maximum.", nameof(minKbps));
    }
}

/// <summary>
/// Bitrate controller configuration.
/// </summary>
public class BitrateControllerConfig
{
    /// <summary>Start bitrate, also the ceiling the controller climbs back to.</summary>
    public int StartBitrateKbps { get; set; } = 2000;
    /// <summary>The controller never goes below this.</summary>
    public int MinBitrateKbps { get; set; } = 500;
    /// <summary>Upper limit for the start bitrate.</summary>
    public int MaxBitrateKbps { get; set; } = 30000;
}

/// <summary>
/// What the bitrate controller is doing. The names come from an earlier BBR-style draft
/// and are kept because logs and callers use them.
/// </summary>
public enum BitrateState
{
    /// <summary>No receiver feedback yet (or none for 30 s): the start bitrate.</summary>
    Startup,

    /// <summary>Loss above 10%: lowering the bitrate.</summary>
    Drain,

    /// <summary>Little or no loss: climbing back, or at the ceiling.</summary>
    ProbeBW,

    /// <summary>Holding: loss of 2-10%, or the last feedback is older than 5 s.</summary>
    ProbeRTT
}

/// <summary>
/// RTCP feedback from receiver.
/// </summary>
public class RtcpFeedback
{
    /// <summary>Fraction lost as in an RTCP reception report: 0-255 (255 = all lost).</summary>
    public double? FractionLost { get; set; }
    /// <summary>Round-trip time in milliseconds; logged only.</summary>
    public double? RttMs { get; set; }
    /// <summary>Receiver Estimated Maximum Bitrate in bits per second.</summary>
    public long? RembBps { get; set; }
}

/// <summary>
/// Transport-wide congestion control feedback.
/// </summary>
public class TransportFeedback
{
    /// <summary>Fraction lost, 0-255 as in RTCP.</summary>
    public double? FractionLost { get; set; }
    /// <summary>Round-trip time in milliseconds.</summary>
    public double? RttMs { get; set; }
    /// <summary>Receiver Estimated Maximum Bitrate in bits per second.</summary>
    public long? RembBps { get; set; }
    /// <summary>Per-packet arrival data; not used by the controller yet.</summary>
    public PacketFeedback[]? Packets { get; set; }
}

/// <summary>
/// Per-packet feedback for transport-wide CC.
/// </summary>
public class PacketFeedback
{
    /// <summary>Transport-wide sequence number.</summary>
    public uint SequenceNumber { get; set; }
    /// <summary>Send time in milliseconds.</summary>
    public long SendTimeMs { get; set; }
    /// <summary>Arrival time in milliseconds.</summary>
    public long ReceiveTimeMs { get; set; }
    /// <summary>True when the packet arrived with an ECN congestion mark.</summary>
    public bool EcnMarked { get; set; }
}