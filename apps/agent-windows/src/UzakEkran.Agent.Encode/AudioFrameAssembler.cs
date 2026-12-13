using System;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Turns captured audio into the fixed frames an Opus encoder takes: 48 kHz, 1 or 2
/// channels, 20 ms (960 samples per channel) by default.
///
/// WASAPI hands over the device's audio in chunks of about 10 ms, in the format it was
/// asked for or, where Windows cannot convert, in the device's own mix format: 44.1 kHz
/// and 5.1/7.1 devices are common. Other rates are resampled linearly and more channels are
/// mixed down to stereo (front left/right, centre and surrounds; LFE is left out).
/// Not thread-safe: one capture thread pushes.
/// </summary>
public sealed class AudioFrameAssembler
{
    /// <summary>The Opus/WebRTC sample rate.</summary>
    public const int OutputSampleRate = 48000;

    private const float Minus3Db = 0.70710677f;

    private readonly float[] _frame;
    private int _filled; // samples per channel already in _frame

    // Linear resampler state, in input samples.
    private int _inputRate;
    private double _step;            // input samples per output sample
    private double _position;        // where the next output sample falls, relative to the current chunk
    private readonly float[] _previous; // last input sample of the previous chunk (after mixing)
    private bool _havePrevious;
    private float[] _mixed = Array.Empty<float>();

    /// <param name="channels">Output channels: 1 (mono) or 2 (stereo).</param>
    /// <param name="frameMs">Frame length in milliseconds.</param>
    public AudioFrameAssembler(int channels = 2, int frameMs = 20)
    {
        if (channels is < 1 or > 2) throw new ArgumentOutOfRangeException(nameof(channels), "1 or 2 channels");
        if (frameMs <= 0) throw new ArgumentOutOfRangeException(nameof(frameMs));
        Channels = channels;
        FrameSamples = OutputSampleRate * frameMs / 1000;
        _frame = new float[FrameSamples * channels];
        _previous = new float[channels];
    }

    /// <summary>Output channels.</summary>
    public int Channels { get; }

    /// <summary>Samples per channel in one output frame.</summary>
    public int FrameSamples { get; }

    /// <summary>
    /// Adds interleaved samples. <paramref name="onFrame"/> gets every frame completed by
    /// them; the array is reused, so it must be used before the callback returns.
    /// </summary>
    public void Push(ReadOnlySpan<float> interleaved, int sampleRate, int channels, Action<float[]> onFrame)
    {
        if (sampleRate <= 0 || channels <= 0 || interleaved.Length < channels)
        {
            return;
        }

        if (sampleRate != _inputRate)
        {
            // A new device format: start the resampler over.
            _inputRate = sampleRate;
            _step = (double)sampleRate / OutputSampleRate;
            _position = 0;
            _havePrevious = false;
        }

        var inputFrames = interleaved.Length / channels;
        if (_mixed.Length < inputFrames * Channels)
        {
            _mixed = new float[inputFrames * Channels];
        }
        Mix(interleaved, channels, inputFrames, _mixed, Channels);

        if (sampleRate == OutputSampleRate)
        {
            Append(_mixed, inputFrames, onFrame);
            return;
        }

        Resample(inputFrames, onFrame);
    }

    /// <summary>
    /// Drops a partly filled frame and the resampler's history, for audio that does not
    /// continue the samples before it (a pause in the capture, a new session).
    /// </summary>
    public void Reset()
    {
        _filled = 0;
        _position = 0;
        _havePrevious = false;
    }

    private void Append(float[] source, int frames, Action<float[]> onFrame)
    {
        var offset = 0;
        while (offset < frames)
        {
            var take = Math.Min(frames - offset, FrameSamples - _filled);
            Array.Copy(source, offset * Channels, _frame, _filled * Channels, take * Channels);
            _filled += take;
            offset += take;
            if (_filled == FrameSamples)
            {
                onFrame(_frame);
                _filled = 0;
            }
        }
    }

    private void Resample(int inputFrames, Action<float[]> onFrame)
    {
        // Input sample -1 is _previous, 0..inputFrames-1 are this chunk.
        var lastIndex = inputFrames - 1;
        while (_position <= lastIndex)
        {
            var index = (int)Math.Floor(_position);
            var fraction = (float)(_position - index);
            for (var c = 0; c < Channels; c++)
            {
                var a = index < 0 ? (_havePrevious ? _previous[c] : _mixed[c]) : _mixed[index * Channels + c];
                var b = index + 1 <= lastIndex ? _mixed[(index + 1) * Channels + c] : a;
                _frame[_filled * Channels + c] = a + (b - a) * fraction;
            }
            _filled++;
            if (_filled == FrameSamples)
            {
                onFrame(_frame);
                _filled = 0;
            }
            _position += _step;
        }

        Array.Copy(_mixed, lastIndex * Channels, _previous, 0, Channels);
        _havePrevious = true;
        _position -= inputFrames;
    }

    /// <summary>Mixes <paramref name="inChannels"/> interleaved channels down (or up) to <paramref name="outChannels"/>.</summary>
    internal static void Mix(ReadOnlySpan<float> input, int inChannels, int frames, float[] output, int outChannels)
    {
        for (var i = 0; i < frames; i++)
        {
            var s = input.Slice(i * inChannels, inChannels);
            float left, right;
            switch (inChannels)
            {
                case 1:
                    left = right = s[0];
                    break;
                case 6: // 5.1: FL FR FC LFE BL BR (or SL SR)
                    left = s[0] + Minus3Db * (s[2] + s[4]);
                    right = s[1] + Minus3Db * (s[2] + s[5]);
                    break;
                case 8: // 7.1: FL FR FC LFE BL BR SL SR
                    left = s[0] + Minus3Db * (s[2] + s[4] + s[6]);
                    right = s[1] + Minus3Db * (s[2] + s[5] + s[7]);
                    break;
                default: // stereo, and layouts whose first two channels are front left/right
                    left = s[0];
                    right = s[1];
                    break;
            }

            if (outChannels == 1)
            {
                output[i] = Math.Clamp((left + right) * 0.5f, -1f, 1f);
            }
            else
            {
                output[i * 2] = Math.Clamp(left, -1f, 1f);
                output[i * 2 + 1] = Math.Clamp(right, -1f, 1f);
            }
        }
    }
}
