using System.Net;
using System.Net.Sockets;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class VideoTimestampTests
{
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
        var destination = (IPEndPoint)receiver.Client.LocalEndPoint!;
        using var session = new RTPSession(false, false, false, IPAddress.Loopback);
        session.addTrack(new MediaStreamTrack(new List<VideoFormat> { new(codec, 96) }, MediaStreamStatusEnum.SendOnly));
        session.SetDestination(SDPMediaTypesEnum.video, destination, destination);

        var sample = codec == VideoCodecsEnum.H264 ? H264Frame : Vp8Frame;
        // The first frame, one 33 ms later, then a still screen for a second.
        foreach (var elapsed in new uint[] { 0, 2970, 90000 })
        {
            WebRtcClient.SendVideoFrame(session, elapsed, sample);
        }

        var timestamps = new List<uint>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (timestamps.Count < 3)
        {
            var packet = new RTPPacket((await receiver.ReceiveAsync(timeout.Token)).Buffer);
            if (packet.Header.PayloadType != 96) continue; // RTCP
            Assert.True(packet.GetPayloadLength() > 1, "advancing the clock must not send a packet");
            timestamps.Add(packet.Header.Timestamp);
        }

        Assert.Equal(2970u, timestamps[1] - timestamps[0]);
        Assert.Equal(90000u, timestamps[2] - timestamps[1]);
    }
}
