using System.Buffers.Binary;
using System.Text;

namespace UzakEkran.Agent.Recording;

/// <summary>
/// VP8 in WebM (Matroska), for the sessions of a computer without an H.264 encoder.
/// </summary>
internal sealed class WebmContainer : Container
{
    private const int ClockPerMs = Clock / 1000;
    private static readonly DateTime Epoch = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // Element ids.
    private const uint Segment = 0x18538067, Info = 0x1549A966, Tracks = 0x1654AE6B, Cluster = 0x1F43B675, Cues = 0x1C53BB6B;

    /// <summary>A block's time is 16 bits from its cluster's.</summary>
    private const long MaxClusterMs = 30_000;

    /// <summary>A cluster's id and size.</summary>
    private const int ClusterHeader = 4 + 8;

    private static readonly byte[] FileHeader = Element(0x1A45DFA3,
        Number(0x4286, 1), // version
        Number(0x42F7, 1), // version needed to read
        Number(0x42F2, 4), // longest id
        Number(0x42F3, 8), // longest size
        Element(0x4282, "webm"),
        Number(0x4287, 4), // WebM version, and the one needed to read
        Number(0x4285, 2));

    private long _clusterMs = -1;

    public override string Extension => ".webm";
    public override string MimeType => "video/webm";

    /// <summary>RFC 6386 9.1: the first bit is 0 in a keyframe.</summary>
    public override bool IsKeyFrame(ReadOnlySpan<byte> frame) => frame.Length > 0 && (frame[0] & 1) == 0;

    /// <summary>RFC 6386 9.1: a start code and the size follow a keyframe's 3-byte tag.</summary>
    public override PictureFormat? ReadFormat(ReadOnlySpan<byte> keyFrame)
    {
        if (keyFrame.Length < 10 || keyFrame[3] != 0x9D || keyFrame[4] != 0x01 || keyFrame[5] != 0x2A) return null;
        var width = BinaryPrimitives.ReadUInt16LittleEndian(keyFrame[6..]) & 0x3FFF;
        var height = BinaryPrimitives.ReadUInt16LittleEndian(keyFrame[8..]) & 0x3FFF;
        return width > 0 && height > 0 ? new PictureFormat(width, height, Array.Empty<byte>(), Array.Empty<byte>()) : null;
    }

    public override void Begin(Stream media, PictureFormat format) => media.Write(Front(format, DateTime.UnixEpoch, 0, 0, 0));

    /// <summary>Everything before the first cluster. Its length does not depend on the numbers.</summary>
    private static byte[] Front(PictureFormat format, DateTime startedAt, double durationMs, long segmentEnd, long cuesStart)
    {
        var info = Element(Info,
            Number(0x2AD7B1, 1_000_000), // times in ms
            Element(0x4489, BigEndian(BitConverter.DoubleToInt64Bits(durationMs))),
            Element(0x4461, BigEndian((startedAt - Epoch).Ticks * 100)),
            Element(0x4D80, "UzakEkran"),
            Element(0x5741, "UzakEkran"));
        var tracks = Element(Tracks, Element(0xAE,
            Number(0xD7, 1), // track number
            Number(0x73C5, 1), // track id
            Number(0x9C, 0), // no lacing
            Element(0x86, "V_VP8"),
            Number(0x83, 1), // video
            Element(0xE0,
                Number(0xB0, format.Width),
                Number(0xBA, format.Height),
                // What the encoder is fed (I420Converter): BT.601 matrix, limited range.
                Element(0x55B0, Number(0x55B1, 6), Number(0x55B9, 1), Number(0x55BA, 1), Number(0x55BB, 1)))));

        // Positions count from the start of the segment's content.
        var content = FileHeader.Length + 4 + 8;
        byte[] SeekHead(long infoAt, long tracksAt) => Element(0x114D9B74, Seek(Info, infoAt), Seek(Tracks, tracksAt), Seek(Cues, cuesStart - content));
        var seekLength = SeekHead(0, 0).Length;
        return Concat(
            FileHeader,
            Id(Segment), Size(segmentEnd - content),
            SeekHead(seekLength, seekLength + info.Length), info, tracks);
    }

    private static byte[] Seek(uint id, long position) => Element(0x4DBB, Element(0x53AB, Id(id)), Number(0x53AC, position));

    public override void Append(Stream media, RecordingIndex.Writer index, byte[] frame, bool key, long time)
    {
        var ms = time / ClockPerMs;
        if (key || _clusterMs < 0 || ms - _clusterMs > MaxClusterMs)
        {
            index.Cluster(media.Position, time);
            _clusterMs = ms;
            media.Write(Id(Cluster));
            media.Write(Size(0));
            media.Write(Number(0xE7, ms));
        }

        var start = media.Position;
        media.Write(Id(0xA3)); // SimpleBlock
        media.Write(Size(4 + frame.Length));
        Span<byte> block = stackalloc byte[4];
        block[0] = 0x81; // track 1
        BinaryPrimitives.WriteInt16BigEndian(block[1..], (short)(ms - _clusterMs));
        block[3] = key ? (byte)0x80 : (byte)0;
        media.Write(block);
        media.Write(frame);
        index.Frame(media.Position, (int)(media.Position - start), time, key);
    }

    public override void Finish(Stream media, RecordingIndex index, long endTime)
    {
        var frames = index.Frames;
        var mediaEnd = frames[^1].End;
        var clusters = index.Clusters.Where(c => c.Start < mediaEnd).ToList();
        var cuePoints = new List<byte[]>();
        var frame = 0;
        for (var i = 0; i < clusters.Count; i++)
        {
            var end = i + 1 < clusters.Count ? clusters[i + 1].Start : mediaEnd;
            media.Position = clusters[i].Start + 4;
            media.Write(Size(end - clusters[i].Start - ClusterHeader));

            while (frames[frame].End <= clusters[i].Start) frame++;
            if (!frames[frame].Key) continue; // cannot be played from here
            cuePoints.Add(Element(0xBB,
                Number(0xB3, clusters[i].Time / ClockPerMs),
                Element(0xB7, Number(0xF7, 1), Number(0xF1, clusters[i].Start - FileHeader.Length - 4 - 8))));
        }

        media.SetLength(mediaEnd);
        media.Position = mediaEnd;
        media.Write(Element(Cues, cuePoints.ToArray()));
        var segmentEnd = media.Position;
        media.Position = 0;
        media.Write(Front(index.Formats[0], index.StartedAt, (double)Math.Max(endTime, frames[^1].Time) / ClockPerMs, segmentEnd, mediaEnd));
    }

    private static byte[] Id(uint id) => BigEndian(id).AsSpan(8 - (id > 0xFFFFFF ? 4 : id > 0xFFFF ? 3 : id > 0xFF ? 2 : 1)).ToArray();

    /// <summary>A size, always in 8 bytes.</summary>
    private static byte[] Size(long size) => BigEndian(size | 1L << 56);

    private static byte[] Element(uint id, params byte[][] content)
    {
        var body = Concat(content);
        return Concat(Id(id), Size(body.Length), body);
    }

    private static byte[] Element(uint id, string text) => Element(id, Encoding.ASCII.GetBytes(text));

    /// <summary>An unsigned number, always in 8 bytes.</summary>
    private static byte[] Number(uint id, long value) => Element(id, BigEndian(value));

    private static byte[] BigEndian(long value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
}
