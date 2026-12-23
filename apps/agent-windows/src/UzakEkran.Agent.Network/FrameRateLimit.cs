namespace UzakEkran.Agent.Network;

/// <summary>
/// Holds a stream of frames to a target rate on average, and lets a single frame come up to
/// 40% of an interval early. Captured frames do not arrive evenly (the GPU readback takes
/// 8 to 15 ms): a plain minimum gap would hold back a frame that is a few milliseconds early,
/// and the next frame would then replace it.
/// </summary>
public sealed class FrameRateLimit
{
    private const double EarlyShare = 0.4;

    private double _nextMs;

    public bool IsDue(double nowMs, double framesPerSecond) =>
        nowMs >= _nextMs - 1000.0 / framesPerSecond * EarlyShare;

    public void Sent(double nowMs, double framesPerSecond) =>
        _nextMs = Math.Max(_nextMs, nowMs) + 1000.0 / framesPerSecond;
}
