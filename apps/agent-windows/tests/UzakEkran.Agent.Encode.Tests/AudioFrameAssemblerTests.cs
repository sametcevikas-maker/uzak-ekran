using UzakEkran.Agent.Encode;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

public class AudioFrameAssemblerTests
{
    private static float[] Tone(int rate, int channels, int frames, double hz, int startFrame = 0, float amplitude = 0.5f)
    {
        var samples = new float[frames * channels];
        for (var i = 0; i < frames; i++)
        {
            var v = (float)(amplitude * Math.Sin(2 * Math.PI * hz * (startFrame + i) / rate));
            for (var c = 0; c < channels; c++) samples[i * channels + c] = c == 0 ? v : v * 0.5f;
        }
        return samples;
    }

    private static List<float[]> PushAll(AudioFrameAssembler assembler, float[] samples, int rate, int channels, int chunkFrames)
    {
        var frames = new List<float[]>();
        for (var offset = 0; offset < samples.Length; offset += chunkFrames * channels)
        {
            var count = Math.Min(chunkFrames * channels, samples.Length - offset);
            assembler.Push(samples.AsSpan(offset, count), rate, channels, f => frames.Add((float[])f.Clone()));
        }
        return frames;
    }

    [Fact]
    public void At48kStereo_10msChunksBecomeExact20msFrames()
    {
        var assembler = new AudioFrameAssembler(2, 20);
        var input = Tone(48000, 2, 4800, 440); // 100 ms
        var frames = PushAll(assembler, input, 48000, 2, 480);

        Assert.Equal(5, frames.Count);
        Assert.All(frames, f => Assert.Equal(960 * 2, f.Length));
        // Frames are the input, in order, across chunk boundaries.
        Assert.Equal(input, frames.SelectMany(f => f).ToArray());
    }

    [Fact]
    public void Resamples44100ToTheSameToneAt48k()
    {
        var assembler = new AudioFrameAssembler(2, 20);
        // 1 s of 1 kHz in 441-sample (10 ms) chunks.
        var frames = PushAll(assembler, Tone(44100, 2, 44100, 1000), 44100, 2, 441);

        // 48 000 output samples per second, minus the partly filled last frame.
        Assert.InRange(frames.Count, 49, 50);
        var output = frames.SelectMany(f => f).ToArray();
        var expected = Tone(48000, 2, output.Length / 2, 1000);
        var maxError = output.Zip(expected, (a, b) => Math.Abs(a - b)).Max();
        Assert.True(maxError < 0.02f, $"max error {maxError}");
    }

    [Fact]
    public void MixesSurroundDownToStereo_WithoutTheLfe()
    {
        var assembler = new AudioFrameAssembler(2, 20);
        // 5.1: FL=0.1 FR=0.2 FC=0.4 LFE=0.9 BL=0.2 BR=0.0
        var input = new float[960 * 6];
        for (var i = 0; i < 960; i++)
        {
            input[i * 6] = 0.1f; input[i * 6 + 1] = 0.2f; input[i * 6 + 2] = 0.4f;
            input[i * 6 + 3] = 0.9f; input[i * 6 + 4] = 0.2f; input[i * 6 + 5] = 0f;
        }
        var frames = PushAll(assembler, input, 48000, 6, 960);

        var frame = Assert.Single(frames);
        Assert.Equal(0.1f + 0.70710677f * (0.4f + 0.2f), frame[0], 4);
        Assert.Equal(0.2f + 0.70710677f * 0.4f, frame[1], 4);
    }

    [Fact]
    public void MonoOutputAveragesLeftAndRight()
    {
        var assembler = new AudioFrameAssembler(1, 20);
        var input = new float[960 * 2];
        for (var i = 0; i < 960; i++) { input[i * 2] = 0.6f; input[i * 2 + 1] = 0.2f; }
        var frame = Assert.Single(PushAll(assembler, input, 48000, 2, 480));
        Assert.Equal(960, frame.Length);
        Assert.All(frame, s => Assert.Equal(0.4f, s, 5));
    }

    [Fact]
    public void ResetDropsAPartFrame()
    {
        var assembler = new AudioFrameAssembler(2, 20);
        var frames = new List<float[]>();
        assembler.Push(new float[700 * 2], 48000, 2, f => frames.Add(f));
        assembler.Reset();
        assembler.Push(Enumerable.Repeat(0.25f, 960 * 2).ToArray(), 48000, 2, f => frames.Add((float[])f.Clone()));

        var frame = Assert.Single(frames);
        Assert.All(frame, s => Assert.Equal(0.25f, s));
    }
}
