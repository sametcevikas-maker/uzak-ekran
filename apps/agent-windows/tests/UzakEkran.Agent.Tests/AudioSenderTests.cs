using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Encode;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class AudioSenderTests
{
    private sealed class FakeAudioCapture : IAudioCapture
    {
        public event Action<AudioFrame>? FrameCaptured;
        public bool IsCapturing { get; set; }
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public int SampleRate => 48000;
        public int Channels => 2;
        public IReadOnlyList<AudioDeviceInfo> AvailableDevices => Array.Empty<AudioDeviceInfo>();
        public string? DeviceId { get; set; }
        public bool EnableEchoCancellation { get; set; }
        public bool EnableNoiseSuppression { get; set; }
        public bool EnableAutoGainControl { get; set; }
        public Task<bool> StartAsync(CancellationToken cancellationToken = default) { Starts++; IsCapturing = true; return Task.FromResult(true); }
        public Task StopAsync() { Stops++; IsCapturing = false; return Task.CompletedTask; }
        public AudioCaptureStatistics GetStatistics() => new();
        public void Dispose() { }

        /// <summary>10 ms of 48 kHz stereo: a tone, or silence.</summary>
        public void Deliver(bool silent, int index)
        {
            var samples = new float[480 * 2];
            if (!silent)
            {
                for (var i = 0; i < 480; i++)
                {
                    samples[i * 2] = samples[i * 2 + 1] = (float)(0.3 * Math.Sin(2 * Math.PI * 440 * (index * 480 + i) / 48000.0));
                }
            }
            FrameCaptured?.Invoke(new AudioFrame { Samples = samples, SampleCount = 480, SampleRate = 48000, Channels = 2 });
        }
    }

    private sealed class Harness
    {
        public long Now;
        public readonly FakeAudioCapture Capture = new();
        public readonly List<(uint Duration, int Bytes)> Sent = new();
        public readonly AudioSender Sender;
        private int _chunk;

        public Harness()
        {
            Sender = new AudioSender(Capture, new OpusAudioEncoder(NullLogger<OpusAudioEncoder>.Instance),
                new AudioConfig { Channels = 2, TargetBitrateKbps = 64, OpusComplexity = 5 }, NullLogger.Instance, () => Now);
        }

        /// <summary>Delivers <paramref name="chunks"/> 10 ms chunks, 10 ms apart.</summary>
        public void Play(int chunks, bool silent = false)
        {
            for (var i = 0; i < chunks; i++)
            {
                Capture.Deliver(silent, _chunk++);
                Now += 10;
            }
        }

        public long TotalDuration => Sent.Sum(s => (long)s.Duration);
    }

    [Fact]
    public void SendsOneOpusPacketPer20ms_OnlyWhileStarted()
    {
        var h = new Harness();
        h.Play(10);
        Assert.Empty(h.Sent); // not started: nothing captured is sent

        h.Sender.Start((duration, sample) => h.Sent.Add((duration, sample.Length)));
        Assert.Equal(1, h.Capture.Starts);
        h.Play(100); // 1 s

        Assert.Equal(50, h.Sent.Count);
        Assert.All(h.Sent, s => Assert.Equal(960u, s.Duration));
        Assert.All(h.Sent, s => Assert.InRange(s.Bytes, 20, 1275));

        h.Sender.Stop();
        Assert.Equal(1, h.Capture.Stops);
        h.Play(10);
        Assert.Equal(50, h.Sent.Count);
    }

    [Fact]
    public void Silence_OnlyAdvancesTheTimestamp()
    {
        var h = new Harness();
        h.Sender.Start((duration, sample) => h.Sent.Add((duration, sample.Length)));
        h.Play(20);
        h.Play(40, silent: true);
        h.Play(20);

        Assert.Equal(40, h.Sent.Count);
        Assert.Equal(20, h.Sent.Count(s => s.Bytes == 0)); // 400 ms of silence: 20 frames not sent
        Assert.Equal(80 * 480, h.TotalDuration); // the timeline stays continuous
    }

    [Fact]
    public void CapturePause_MovesTheTimestampOnByThePause()
    {
        var h = new Harness();
        h.Sender.Start((duration, sample) => h.Sent.Add((duration, sample.Length)));
        h.Play(20);                 // 200 ms of sound
        h.Now += 2000;              // nothing plays: WASAPI loopback delivers nothing
        h.Play(20);                 // sound again

        var jump = Assert.Single(h.Sent, s => s.Bytes == 0);
        Assert.InRange(jump.Duration, 1900u * 48, 2100u * 48);
        // The second sound is stamped where it happened on the wall clock (±1 frame).
        Assert.InRange(h.TotalDuration, (h.Now - 20) * 48, (h.Now + 20) * 48);
    }

    [Fact]
    public void NewSession_StartsTheTimelineOver()
    {
        var h = new Harness();
        h.Sender.Start((duration, sample) => h.Sent.Add((duration, sample.Length)));
        h.Play(20);
        h.Sender.Stop();
        h.Now += 60_000;
        h.Sent.Clear();

        h.Sender.Start((duration, sample) => h.Sent.Add((duration, sample.Length)));
        h.Play(20);
        Assert.Equal(10, h.Sent.Count);
        Assert.All(h.Sent, s => Assert.True(s.Bytes > 0)); // no catch-up jump for the time between sessions
        Assert.Equal(2, h.Capture.Starts);
    }

    // The audio part of a Chrome offer from the panel (recvonly Opus).
    private const string AudioSection =
        "m=audio 9 UDP/TLS/RTP/SAVPF 111 63 9 0 8 13 110 126\r\nc=IN IP4 0.0.0.0\r\na=mid:1\r\na=recvonly\r\n" +
        "a=rtpmap:111 opus/48000/2\r\na=fmtp:111 minptime=10;useinbandfec=1;stereo=1;sprop-stereo=1\r\n";

    [Theory]
    [InlineData("v=0\r\nm=video 9 UDP/TLS/RTP/SAVPF 96\r\na=recvonly\r\n" + AudioSection + "m=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\n", true)]
    [InlineData("v=0\r\nm=video 9 UDP/TLS/RTP/SAVPF 96\r\na=recvonly\r\nm=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\n", false)] // older panel
    [InlineData("v=0\r\nm=audio 0 UDP/TLS/RTP/SAVPF 111\r\na=rtpmap:111 opus/48000/2\r\n", false)] // rejected section
    [InlineData("v=0\r\nm=audio 9 UDP/TLS/RTP/SAVPF 111\r\na=inactive\r\n", false)]
    [InlineData("v=0\r\nm=audio 9 UDP/TLS/RTP/SAVPF 111\na=sendrecv\n", true)]
    [InlineData("", false)]
    public void OfferReceivesAudio(string sdp, bool expected)
    {
        Assert.Equal(expected, AudioSender.OfferReceivesAudio(sdp));
    }
}
