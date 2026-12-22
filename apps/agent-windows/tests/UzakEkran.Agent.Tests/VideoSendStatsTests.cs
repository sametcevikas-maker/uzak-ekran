using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class VideoSendStatsTests
{
    [Fact]
    public void SummarisesThePeriod()
    {
        var stats = new VideoSendStats(periodMs: 1000);
        Assert.Null(stats.Record(0, 10_000, 40, keyframe: true));
        Assert.Null(stats.Record(100, 10_000, 20, keyframe: false));
        Assert.Null(stats.Record(600, 10_000, 30, keyframe: false)); // 500 ms pause
        var report = stats.Record(1000, 10_000, 30, keyframe: false);

        Assert.NotNull(report);
        var r = report!.Value;
        Assert.Equal(1.0, r.Seconds);
        Assert.Equal(4, r.Frames);
        Assert.Equal(4.0, r.Fps);
        Assert.Equal(320, r.Kbps); // 40 000 bytes in a second
        Assert.Equal(1, r.Keyframes);
        Assert.Equal(30.0, r.EncodeMsAverage);
        Assert.Equal(40.0, r.EncodeMsMax);
        Assert.Equal(500, r.MaxGapMs);
    }

    [Fact]
    public void NextPeriodStartsClean()
    {
        var stats = new VideoSendStats(periodMs: 1000);
        stats.Record(0, 10_000, 90, keyframe: true);
        Assert.NotNull(stats.Record(1000, 10_000, 10, keyframe: false));

        Assert.Null(stats.Record(1100, 1_000, 5, keyframe: false));
        var r = stats.Record(2000, 1_000, 5, keyframe: false)!.Value;
        Assert.Equal(2, r.Frames);
        Assert.Equal(0, r.Keyframes);
        Assert.Equal(5.0, r.EncodeMsMax);
        Assert.Equal(900, r.MaxGapMs); // the gaps of this period only
    }

    [Fact]
    public void ResetForgetsTheLastFrame()
    {
        var stats = new VideoSendStats(periodMs: 1000);
        stats.Record(0, 1, 1, keyframe: true);
        stats.Reset();
        // A new session 60 s later: the time between sessions is not a stutter.
        stats.Record(60_000, 1, 1, keyframe: true);
        var r = stats.Record(61_000, 1, 1, keyframe: false)!.Value;
        Assert.Equal(1000, r.MaxGapMs);
    }

    [Fact]
    public void ReportsCaptureAndInputDelay()
    {
        var stats = new VideoSendStats(periodMs: 1000);
        stats.RecordLatency(20);
        stats.Record(0, 1_000, 10, keyframe: true);
        stats.RecordLatency(40);
        stats.RecordInputLatency(70);
        stats.RecordInputLatency(-1); // ignored
        var r = stats.Record(1000, 1_000, 10, keyframe: false)!.Value;

        Assert.Equal(30.0, r.LatencyMsAverage);
        Assert.Equal(40.0, r.LatencyMsMax);
        Assert.Equal(70.0, r.InputMsAverage);
        Assert.Equal(70.0, r.InputMsMax);
        Assert.Equal(1, r.InputSamples);

        stats.Record(1100, 1_000, 10, keyframe: false);
        var next = stats.Record(2000, 1_000, 10, keyframe: false)!.Value;
        Assert.Equal(0, next.InputSamples);
        Assert.Equal(0.0, next.LatencyMsAverage);
    }
}
