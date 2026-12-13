using Concentus;
using Microsoft.Extensions.Logging.Abstractions;
using UzakEkran.Agent.Encode;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

public class OpusAudioEncoderTests
{
    /// <summary>Power of <paramref name="hz"/> in the signal (Goertzel).</summary>
    private static double Power(ReadOnlySpan<float> mono, int rate, double hz)
    {
        var coeff = 2 * Math.Cos(2 * Math.PI * hz / rate);
        double s1 = 0, s2 = 0;
        foreach (var x in mono)
        {
            var s0 = x + coeff * s1 - s2;
            s2 = s1;
            s1 = s0;
        }
        return s1 * s1 + s2 * s2 - coeff * s1 * s2;
    }

    /// <summary>
    /// Regression: the encoder was written against Concentus 1.0 (OpusEncoder.Create) while
    /// the app ships Concentus 2.x through SIPSorcery, where that method does not exist.
    /// </summary>
    [Fact]
    public void EncodesStereoThatDecodesBackToTheSameTone()
    {
        using var encoder = new OpusAudioEncoder(NullLogger<OpusAudioEncoder>.Instance);
        Assert.True(encoder.Initialize(48000, 2, 64, 20, 5));
        Assert.Equal(960, encoder.FrameSize);

        var decoder = OpusCodecFactory.CreateDecoder(48000, 2);
        var decodedLeft = new List<float>();
        var pcm = new float[960 * 2];
        var output = new float[960 * 2];
        for (var frame = 0; frame < 50; frame++) // 1 s
        {
            for (var i = 0; i < 960; i++)
            {
                var t = (frame * 960 + i) / 48000.0;
                pcm[i * 2] = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * t));
                pcm[i * 2 + 1] = (float)(0.5 * Math.Sin(2 * Math.PI * 1500 * t));
            }
            var encoded = encoder.EncodeSamples(pcm, pcm.Length);
            Assert.NotNull(encoded);
            Assert.InRange(encoded!.Data.Length, 20, 1275);
            Assert.Equal(960u, encoded.RtpDuration);

            var samples = decoder.Decode(encoded.Data, output, 960, false);
            Assert.Equal(960, samples);
            for (var i = 0; i < 960; i++) decodedLeft.Add(output[i * 2]);
        }

        // Left channel: 440 Hz, not the right channel's 1500 Hz (stereo kept apart).
        var steady = decodedLeft.Skip(4800).ToArray();
        Assert.True(Power(steady, 48000, 440) > 100 * Power(steady, 48000, 1500));
        var rms = Math.Sqrt(steady.Average(s => s * s));
        Assert.InRange(rms, 0.25, 0.45); // 0.5 / sqrt(2) = 0.35

        var stats = encoder.GetStatistics();
        Assert.Equal(50, stats.FramesEncoded);
        Assert.InRange(stats.AverageBitrateKbps, 30, 100);
    }

    [Fact]
    public void RejectsWrongFrameSizesAndSettings()
    {
        using var encoder = new OpusAudioEncoder(NullLogger<OpusAudioEncoder>.Instance);
        Assert.False(encoder.Initialize(44100, 2, 64));
        Assert.False(encoder.Initialize(48000, 3, 64));
        Assert.False(encoder.Initialize(48000, 2, 64, frameSizeMs: 25));
        Assert.True(encoder.Initialize(48000, 1, 32, 20, 0));
        Assert.Null(encoder.EncodeSamples(new float[100], 100));
    }
}
