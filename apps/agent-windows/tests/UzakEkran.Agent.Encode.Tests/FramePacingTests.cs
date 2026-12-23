using System.Diagnostics;
using UzakEkran.Agent.Capture;
using UzakEkran.Agent.Network;
using Xunit;
using Xunit.Abstractions;

namespace UzakEkran.Agent.Encode.Tests;

[Collection(RealTimeCollection.Name)]
public class FramePacingTests
{
    private readonly ITestOutputHelper _output;

    public FramePacingTests(ITestOutputHelper output) => _output = output;

    [SkippableTheory]
    [InlineData(2)]
    [InlineData(11)] // field (PCASZYHOME): GPU copy + readback; the picture stayed at 22 fps
    [InlineData(20)]
    public void ThirtyFps_IsReached_WhateverTheWorkPerFrame(int workMs)
    {
        using var pacer = new FramePacer(30);
        Skip.IfNot(pacer.IsHighResolution, "no high-resolution timer on this Windows");
        const int frames = 60;
        var gaps = new List<double>();
        var clock = Stopwatch.StartNew();
        var last = 0.0;
        for (var i = 0; i < frames; i++)
        {
            var workEnd = clock.Elapsed.TotalMilliseconds + workMs;
            while (clock.Elapsed.TotalMilliseconds < workEnd) Thread.SpinWait(50);
            Assert.True(pacer.Wait(CancellationToken.None));
            var now = clock.Elapsed.TotalMilliseconds;
            gaps.Add(now - last);
            last = now;
        }

        var fps = frames * 1000.0 / last;
        gaps.Sort();
        _output.WriteLine($"{workMs} ms of work: {fps:0.0} fps, gap median {gaps[frames / 2]:0.0} ms, p90 {gaps[frames * 9 / 10]:0.0} ms, max {gaps[^1]:0.0} ms");
        Assert.InRange(fps, 28.5, 31.5);
    }

    [Fact]
    public void Wait_ReturnsFalse_WhenCancelled()
    {
        using var pacer = new FramePacer(1);
        using var cancel = new CancellationTokenSource(50);
        var clock = Stopwatch.StartNew();

        Assert.False(pacer.Wait(cancel.Token));
        Assert.True(clock.ElapsedMilliseconds < 800, $"cancelling took {clock.ElapsedMilliseconds} ms");
    }

    [Theory]
    [InlineData(100, 105, 133)]  // on time: the next tick of the same schedule
    [InlineData(100, 150, 133)]  // a little late: keep the schedule, catch up
    [InlineData(100, 1100, 1100)] // the screen was still for a second: start again from now
    public void NextDue_KeepsTheScheduleUnlessFarBehind(double due, double now, double expected)
    {
        Assert.Equal(expected, FramePacer.NextDue(due, now, 33));
    }

    [Fact]
    public void RateLimit_LetsUnevenFramesThrough()
    {
        // 30 fps capture whose frames arrive up to 6 ms early or late.
        var limit = new FrameRateLimit();
        var jitter = new[] { 0, 6, -6, 3, -5, 6, -6, 0, 5, -4 };
        for (var i = 0; i < 300; i++)
        {
            var now = 1000 + i * 1000.0 / 30 + jitter[i % jitter.Length];
            Assert.True(limit.IsDue(now, 30), $"frame {i} was held back");
            limit.Sent(now, 30);
        }
    }

    [Theory]
    [InlineData(60)]
    [InlineData(144)]
    public void RateLimit_HoldsAFasterSourceToTheTarget(int sourceFps)
    {
        var limit = new FrameRateLimit();
        var sent = 0;
        for (var i = 0; i < sourceFps * 10; i++)
        {
            var now = i * 1000.0 / sourceFps;
            if (!limit.IsDue(now, 30)) continue;
            limit.Sent(now, 30);
            sent++;
        }
        Assert.InRange(sent, 270, 302);
    }
}
