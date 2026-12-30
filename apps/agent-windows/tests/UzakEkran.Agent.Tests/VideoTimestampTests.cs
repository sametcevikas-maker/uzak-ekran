using System.Net;
using System.Net.Sockets;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class VideoTimestampTests
{
    private const int PauseMs = 600;
    private static readonly byte[] H264Frame = { 0, 0, 0, 1, 0x41, 1, 2, 3, 4, 5, 6, 7 };
    private static readonly byte[] Vp8Frame = { 0x11, 1, 2, 3, 4, 5, 6, 7 };

    // Regression: in H.264 sessions every frame had the same RTP timestamp. The browser decoded
    // 30 frames a second and showed about one.
    [Theory]
    [InlineData(VideoCodecsEnum.H264)]
    [InlineData(VideoCodecsEnum.VP8)]
    public async Task EachFrame_IsStampedWithTheTimeSinceThePreviousOne(VideoCodecsEnum codec)
    {
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var session = SessionTo(receiver, new MediaStreamTrack(new List<VideoFormat> { new(codec, 96) }, MediaStreamStatusEnum.SendOnly));

        var sample = codec == VideoCodecsEnum.H264 ? H264Frame : Vp8Frame;
        // The first frame, one 33 ms later, then a still screen. The wait is real: SIPSorcery
        // sees a pause by the clock, and must not add it a second time.
        WebRtcClient.SendVideoFrame(session, 0, sample);
        WebRtcClient.SendVideoFrame(session, 2970, sample);
        await Task.Delay(PauseMs);
        WebRtcClient.SendVideoFrame(session, PauseMs * 90, sample);

        var timestamps = await TimestampsAsync(receiver, 3);
        Assert.Equal(2970u, timestamps[1] - timestamps[0]);
        Assert.Equal(PauseMs * 90u, timestamps[2] - timestamps[1]);
    }

    [Fact]
    public async Task SoundAfterSilence_IsStampedWithTheTimeThatPassed()
    {
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var session = SessionTo(receiver, new MediaStreamTrack(new AudioFormat(AudioCodecsEnum.OPUS, 96, 48000, 2), MediaStreamStatusEnum.SendOnly));

        // As AudioSender sends: 20 ms of sound, then silence that only takes its time.
        WebRtcClient.SendAudioFrame(session, 960, Vp8Frame);
        await Task.Delay(PauseMs);
        WebRtcClient.SendAudioFrame(session, PauseMs * 48, Array.Empty<byte>());
        WebRtcClient.SendAudioFrame(session, 960, Vp8Frame);

        var timestamps = await TimestampsAsync(receiver, 2);
        Assert.Equal(960u + PauseMs * 48, timestamps[1] - timestamps[0]);
    }

    private static RTPSession SessionTo(UdpClient receiver, MediaStreamTrack track)
    {
        var destination = (IPEndPoint)receiver.Client.LocalEndPoint!;
        var session = new RTPSession(false, false, false, IPAddress.Loopback);
        session.addTrack(track);
        session.SetDestination(track.Kind, destination, destination);
        // As after an offer and answer: only with this does SIPSorcery look for pauses.
        MediaStream stream = track.Kind == SDPMediaTypesEnum.video ? session.VideoStream : session.AudioStream;
        stream.RtcpSession.PayloadSampleRateHz = track.Kind == SDPMediaTypesEnum.video ? 90000 : 48000;
        return session;
    }

    private static async Task<List<uint>> TimestampsAsync(UdpClient receiver, int count)
    {
        var timestamps = new List<uint>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (timestamps.Count < count)
        {
            var packet = new RTPPacket((await receiver.ReceiveAsync(timeout.Token)).Buffer);
            if (packet.Header.PayloadType != 96) continue; // RTCP
            Assert.True(packet.GetPayloadLength() > 1, "advancing the clock must not send a packet");
            timestamps.Add(packet.Header.Timestamp);
        }
        return timestamps;
    }
}
