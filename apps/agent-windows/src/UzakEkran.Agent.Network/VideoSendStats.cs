using System;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Sums up the video the agent sends over a reporting period (10 s by default): frame
/// rate, bit rate, encode time and the longest pause between two frames, the numbers
/// needed to tell a slow encoder from a slow network when the picture stutters.
/// Not thread-safe: the caller records under its encode lock.
/// </summary>
public sealed class VideoSendStats
{
    private readonly long _periodMs;
    private long _periodStartMs = -1;
    private long _lastFrameAtMs = -1;
    private int _frames;
    private int _keyframes;
    private long _bytes;
    private double _encodeMsTotal;
    private double _encodeMsMax;
    private long _maxGapMs;

    /// <summary>Reports every <paramref name="periodMs"/> milliseconds.</summary>
    public VideoSendStats(long periodMs = 10_000)
    {
        _periodMs = periodMs;
    }

    /// <summary>One period's numbers.</summary>
    public readonly record struct Report(
        double Seconds, int Frames, double Fps, double Kbps, int Keyframes,
        double EncodeMsAverage, double EncodeMsMax, long MaxGapMs);

    /// <summary>Records a sent frame; returns the period's report when it is over.</summary>
    public Report? Record(long nowMs, int bytes, double encodeMs, bool keyframe)
    {
        if (_periodStartMs < 0)
        {
            _periodStartMs = nowMs;
        }
        if (_lastFrameAtMs >= 0)
        {
            _maxGapMs = Math.Max(_maxGapMs, nowMs - _lastFrameAtMs);
        }
        _lastFrameAtMs = nowMs;
        _frames++;
        _bytes += bytes;
        _encodeMsTotal += encodeMs;
        _encodeMsMax = Math.Max(_encodeMsMax, encodeMs);
        if (keyframe) _keyframes++;

        var elapsed = nowMs - _periodStartMs;
        if (elapsed < _periodMs)
        {
            return null;
        }

        var seconds = elapsed / 1000.0;
        var report = new Report(
            seconds,
            _frames,
            Math.Round(_frames / seconds, 1),
            Math.Round(_bytes * 8 / 1000.0 / seconds),
            _keyframes,
            Math.Round(_encodeMsTotal / _frames, 1),
            Math.Round(_encodeMsMax, 1),
            _maxGapMs);
        Reset(nowMs);
        return report;
    }

    /// <summary>Starts over, for a new panel session.</summary>
    public void Reset(long nowMs = -1)
    {
        _periodStartMs = nowMs;
        _frames = 0;
        _keyframes = 0;
        _bytes = 0;
        _encodeMsTotal = 0;
        _encodeMsMax = 0;
        _maxGapMs = 0;
        if (nowMs < 0) _lastFrameAtMs = -1;
    }
}
