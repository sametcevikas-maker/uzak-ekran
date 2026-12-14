using Microsoft.Extensions.Logging.Abstractions;
using UzakEkran.Agent.Encode;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

public class BitrateControllerTests
{
    /// <summary>A clock the test moves by hand.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private static (BitrateController Abr, ManualTime Time) Create(int start = 8000, int min = 500, int max = 30000)
    {
        var time = new ManualTime();
        var abr = new BitrateController(NullLogger.Instance,
            new BitrateControllerConfig { StartBitrateKbps = start, MinBitrateKbps = min, MaxBitrateKbps = max }, time);
        return (abr, time);
    }

    private static byte Loss(double fraction) => (byte)Math.Round(fraction * 255);

    /// <summary>Sends a receiver report every second and queries every <paramref name="queryEvery"/>.</summary>
    private static int Run(BitrateController abr, ManualTime time, TimeSpan duration, TimeSpan queryEvery, double loss)
    {
        var last = abr.CurrentBitrateKbps;
        var sinceReport = TimeSpan.FromSeconds(1);
        for (var t = TimeSpan.Zero; t < duration; t += queryEvery)
        {
            if (sinceReport >= TimeSpan.FromSeconds(1))
            {
                abr.OnRtcpFeedback(new RtcpFeedback { FractionLost = Loss(loss), RttMs = 30 });
                sinceReport = TimeSpan.Zero;
            }
            time.Advance(queryEvery);
            sinceReport += queryEvery;
            last = abr.GetTargetBitrateKbps();
        }
        return last;
    }

    [Fact]
    public void WithoutFeedback_StaysAtTheStartBitrate()
    {
        // The bug this replaces: with no feedback the target climbed to 30 Mbps in ~16 s.
        var (abr, time) = Create();
        for (var i = 0; i < 100; i++)
        {
            time.Advance(TimeSpan.FromSeconds(2));
            Assert.Equal(8000, abr.GetTargetBitrateKbps());
        }
        Assert.Equal(BitrateState.Startup, abr.State);
    }

    [Fact]
    public void WithoutLoss_NeverGoesAboveTheStartBitrate()
    {
        var (abr, time) = Create();
        var max = 0;
        for (var i = 0; i < 60; i++)
        {
            abr.OnRtcpFeedback(new RtcpFeedback { FractionLost = 0 });
            time.Advance(TimeSpan.FromSeconds(1));
            max = Math.Max(max, abr.GetTargetBitrateKbps());
        }
        Assert.Equal(8000, max);
        Assert.Equal(BitrateState.ProbeBW, abr.State);
    }

    [Fact]
    public void HeavyLoss_LowersAtOnce_AndStopsAtTheMinimum()
    {
        var (abr, time) = Create();
        abr.OnRtcpFeedback(new RtcpFeedback { FractionLost = Loss(0.20) });
        time.Advance(TimeSpan.FromMilliseconds(100));
        var first = abr.GetTargetBitrateKbps();
        Assert.InRange(first, 7000, 7300); // 8000 × (1 − 0.5 × 0.2)
        Assert.Equal(BitrateState.Drain, abr.State);

        var last = Run(abr, time, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(2), 0.20);
        Assert.Equal(500, last);
    }

    [Fact]
    public void ReportsCloserThanASecond_LowerOnlyOnce()
    {
        var (abr, time) = Create();
        for (var i = 0; i < 5; i++)
        {
            abr.OnRtcpFeedback(new RtcpFeedback { FractionLost = Loss(0.20) });
            time.Advance(TimeSpan.FromMilliseconds(100));
        }
        Assert.InRange(abr.GetTargetBitrateKbps(), 7000, 7300);
    }

    [Fact]
    public void ModerateLoss_Holds()
    {
        var (abr, time) = Create();
        Run(abr, time, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1), 0.30);
        var lowered = abr.CurrentBitrateKbps;
        var held = Run(abr, time, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(2), 0.05);
        Assert.Equal(lowered, held);
        Assert.Equal(BitrateState.ProbeRTT, abr.State);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(2000)]
    public void Recovery_DependsOnTimeNotOnHowOftenItIsAsked(int queryMs)
    {
        var (abr, time) = Create();
        Run(abr, time, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1), 0.40);
        var low = abr.CurrentBitrateKbps;
        Assert.InRange(low, 500, 3000);

        var after10s = Run(abr, time, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(queryMs), 0);

        // 8% a second for 10 s: × 2.16.
        var expected = low * Math.Pow(1.08, 10);
        Assert.InRange(after10s, expected * 0.95, expected * 1.05);
    }

    [Fact]
    public void Recovery_IsNoFasterThanEightPercentASecond()
    {
        var (abr, time) = Create();
        Run(abr, time, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1), 0.40);
        var previous = abr.CurrentBitrateKbps;
        for (var i = 0; i < 20; i++)
        {
            abr.OnRtcpFeedback(new RtcpFeedback { FractionLost = 0 });
            time.Advance(TimeSpan.FromSeconds(1));
            var now = abr.GetTargetBitrateKbps();
            Assert.True(now <= previous * 1.08 + 1, $"{previous} -> {now}");
            previous = now;
        }
    }

    [Fact]
    public void Remb_CapsTheTargetAtOnce()
    {
        var (abr, time) = Create();
        abr.OnRtcpFeedback(new RtcpFeedback { RembBps = 3_000_000 });
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(3000, abr.GetTargetBitrateKbps());
    }

    [Fact]
    public void AfterADrop_StaleFeedbackDoesNotRaiseTheTarget()
    {
        var (abr, time) = Create();
        Run(abr, time, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1), 0.30);
        abr.OnRtcpFeedback(new RtcpFeedback { FractionLost = 0 });
        time.Advance(TimeSpan.FromSeconds(1));
        var lowered = abr.GetTargetBitrateKbps();

        // No reports for 20 s: up for at most the first 5 s, then hold.
        var values = new List<int>();
        for (var i = 0; i < 10; i++)
        {
            time.Advance(TimeSpan.FromSeconds(2));
            values.Add(abr.GetTargetBitrateKbps());
        }
        Assert.True(values[^1] <= lowered * Math.Pow(1.08, 5) + 1, $"{lowered} -> {values[^1]}");
        Assert.Equal(values[^1], values[^5]);
        Assert.Equal(BitrateState.ProbeRTT, abr.State);
    }

    [Fact]
    public void AfterThirtySecondsWithoutFeedback_ReturnsToTheStartBitrate()
    {
        var (abr, time) = Create();
        Run(abr, time, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), 0.40);
        Assert.True(abr.CurrentBitrateKbps < 8000);

        time.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(8000, abr.GetTargetBitrateKbps());
        Assert.Equal(BitrateState.Startup, abr.State);
    }

    [Fact]
    public void Reset_ForgetsTheLastSession()
    {
        var (abr, time) = Create();
        Run(abr, time, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), 0.40);
        abr.Reset();
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(8000, abr.GetTargetBitrateKbps());
    }

    [Theory]
    [InlineData(100, 500, 30000, 500)]
    [InlineData(50000, 500, 30000, 30000)]
    [InlineData(8000, 500, 30000, 8000)]
    public void StartIsClampedToTheLimits(int start, int min, int max, int expected)
    {
        var (abr, time) = Create(start, min, max);
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(expected, abr.GetTargetBitrateKbps());
    }

    [Fact]
    public void TotalLoss_IsAValidReport()
    {
        var (abr, time) = Create();
        var last = Run(abr, time, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1), 1.0);
        Assert.Equal(500, last);
    }

    [Theory]
    [InlineData(0, 30000)]
    [InlineData(-5, 30000)]
    [InlineData(5000, 4000)]
    public void InvalidLimits_AreRejected(int min, int max)
    {
        Assert.Throws<ArgumentException>(() => new BitrateController(NullLogger.Instance,
            new BitrateControllerConfig { StartBitrateKbps = 2000, MinBitrateKbps = min, MaxBitrateKbps = max }));
        var (abr, _) = Create();
        Assert.Throws<ArgumentException>(() => abr.ForceUpdate(min, max));
    }

    [Fact]
    public void ForceUpdate_LowersTheCeiling()
    {
        var (abr, time) = Create();
        abr.ForceUpdate(500, 4000);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(4000, abr.GetTargetBitrateKbps());
    }
}
