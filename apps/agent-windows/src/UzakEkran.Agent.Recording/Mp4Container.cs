using System.Buffers.Binary;
using System.Text;
using UzakEkran.Agent.Encode;

namespace UzakEkran.Agent.Recording;

/// <summary>
/// H.264 in MP4 (ISO/IEC 14496-12 and -15): ftyp, one mdat with all frames, then moov.
/// </summary>
internal sealed class Mp4Container : Container
{
    private const uint MovieTimescale = 1000;
    private static readonly DateTime Epoch = new(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly byte[] FileType = Box("ftyp", b =>
    {
        b.Text("isom");
        b.U32(0x200);
        b.Text("isomiso2avc1mp41");
    });

    // mdat with a 64-bit size.
    private const int MdatHeader = 16;

    public override string Extension => ".mp4";
    public override string MimeType => "video/mp4";

    public override bool IsKeyFrame(ReadOnlySpan<byte> frame) => H264Bitstream.IsKeyFrame(frame);

    public override PictureFormat? ReadFormat(ReadOnlySpan<byte> keyFrame)
    {
        byte[]? sps = null, pps = null;
        foreach (var (offset, length) in H264Bitstream.SplitAnnexB(keyFrame))
        {
            var type = H264Bitstream.NalType(keyFrame[offset]);
            if (type == H264Bitstream.NalSps) sps = keyFrame.Slice(offset, length).ToArray();
            if (type == H264Bitstream.NalPps) pps = keyFrame.Slice(offset, length).ToArray();
        }
        return sps != null && pps != null && H264Bitstream.TryParseSps(sps, out var info)
            ? new PictureFormat(info.Width, info.Height, sps, pps)
            : null;
    }

    public override void Begin(Stream media, PictureFormat format)
    {
        media.Write(FileType);
        WriteMdatHeader(media, MdatHeader);
    }

    private static void WriteMdatHeader(Stream media, long size)
    {
        Span<byte> header = stackalloc byte[MdatHeader];
        BinaryPrimitives.WriteUInt32BigEndian(header, 1);
        Encoding.ASCII.GetBytes("mdat", header[4..]);
        BinaryPrimitives.WriteInt64BigEndian(header[8..], size);
        media.Write(header);
    }

    /// <summary>
    /// MP4 has each NAL unit behind its length instead of a start code. The SPS and PPS stay in the
    /// keyframes although moov has them too: Chrome takes a size that changes in the middle from
    /// there (Safari takes it from moov).
    /// </summary>
    public override void Append(Stream media, RecordingIndex.Writer index, byte[] frame, bool key, long time)
    {
        var size = 0;
        Span<byte> prefix = stackalloc byte[4];
        foreach (var (offset, length) in H264Bitstream.SplitAnnexB(frame))
        {
            BinaryPrimitives.WriteInt32BigEndian(prefix, length);
            media.Write(prefix);
            media.Write(frame, offset, length);
            size += 4 + length;
        }
        index.Frame(media.Position, size, time, key);
    }

    public override void Finish(Stream media, RecordingIndex index, long endTime)
    {
        var mediaEnd = index.Frames[^1].End;
        media.SetLength(mediaEnd);
        media.Position = mediaEnd;
        media.Write(Movie(index, Math.Max(endTime, index.Frames[^1].Time + 1)));
        media.Position = FileType.Length;
        WriteMdatHeader(media, mediaEnd - FileType.Length);
    }

    private static byte[] Movie(RecordingIndex index, long duration)
    {
        var created = (long)(index.StartedAt - Epoch).TotalSeconds;
        var movieDuration = duration * MovieTimescale / Clock;
        var first = index.Formats[index.Frames[0].Format];
        return Box("moov", moov =>
        {
            moov.Put(FullBox("mvhd", LongTimes(created, movieDuration), 0, b =>
            {
                Times(b, created, MovieTimescale, movieDuration);
                b.U32(0x00010000); // rate 1
                b.U16(0x0100); // volume 1
                b.Zero(10);
                Matrix(b);
                b.Zero(24);
                b.U32(2); // next track id
            }));
            moov.Put(Box("trak", trak =>
            {
                trak.Put(FullBox("tkhd", LongTimes(created, movieDuration), 3, b => // enabled, in the movie
                {
                    var wide = LongTimes(created, movieDuration);
                    b.Number(created, wide);
                    b.Number(created, wide);
                    b.U32(1); // track id
                    b.U32(0);
                    b.Number(movieDuration, wide);
                    b.Zero(16); // reserved, layer, group, volume
                    Matrix(b);
                    b.U32((uint)first.Width << 16);
                    b.U32((uint)first.Height << 16);
                }));
                trak.Put(Box("mdia", mdia =>
                {
                    mdia.Put(FullBox("mdhd", LongTimes(created, duration), 0, b =>
                    {
                        Times(b, created, Clock, duration);
                        b.U16(0x55C4); // language: und
                        b.U16(0);
                    }));
                    mdia.Put(FullBox("hdlr", 0, 0, b =>
                    {
                        b.U32(0);
                        b.Text("vide");
                        b.Zero(12);
                        b.Text("VideoHandler\0");
                    }));
                    mdia.Put(Box("minf", minf =>
                    {
                        minf.Put(FullBox("vmhd", 0, 1, b => b.Zero(8)));
                        minf.Put(Box("dinf", dinf => dinf.Put(FullBox("dref", 0, 0, b =>
                        {
                            b.U32(1);
                            b.Put(FullBox("url ", 0, 1, _ => { })); // in this file
                        }))));
                        minf.Put(SampleTable(index, duration));
                    }));
                }));
            }));
        });
    }

    private static byte[] SampleTable(RecordingIndex index, long duration) => Box("stbl", stbl =>
    {
        var frames = index.Frames;
        stbl.Put(FullBox("stsd", 0, 0, b =>
        {
            b.U32((uint)index.Formats.Count);
            foreach (var format in index.Formats) b.Put(SampleEntry(format));
        }));

        // How long each frame is shown, as runs of equal lengths.
        var times = new List<(uint Count, uint Length)>();
        for (var i = 0; i < frames.Count; i++)
        {
            var next = i + 1 < frames.Count ? frames[i + 1].Time : duration;
            var length = (uint)Math.Clamp(next - frames[i].Time, 0, uint.MaxValue);
            if (times.Count > 0 && times[^1].Length == length) times[^1] = (times[^1].Count + 1, length);
            else times.Add((1, length));
        }
        stbl.Put(FullBox("stts", 0, 0, b =>
        {
            b.U32((uint)times.Count);
            foreach (var (count, length) in times)
            {
                b.U32(count);
                b.U32(length);
            }
        }));

        var keys = Enumerable.Range(0, frames.Count).Where(i => frames[i].Key).ToList();
        stbl.Put(FullBox("stss", 0, 0, b =>
        {
            b.U32((uint)keys.Count);
            foreach (var i in keys) b.U32((uint)i + 1);
        }));

        // Chunks of about a second; a chunk has one format.
        var chunks = new List<(long Offset, uint Frames, int Format)>();
        var chunkTime = 0L;
        foreach (var frame in frames)
        {
            if (chunks.Count == 0 || chunks[^1].Format != frame.Format || frame.Time - chunkTime >= Clock)
            {
                chunks.Add((frame.End - frame.Size, 0, frame.Format));
                chunkTime = frame.Time;
            }
            chunks[^1] = chunks[^1] with { Frames = chunks[^1].Frames + 1 };
        }
        stbl.Put(FullBox("stsc", 0, 0, b =>
        {
            var runs = Enumerable.Range(0, chunks.Count)
                .Where(i => i == 0 || chunks[i].Frames != chunks[i - 1].Frames || chunks[i].Format != chunks[i - 1].Format).ToList();
            b.U32((uint)runs.Count);
            foreach (var i in runs)
            {
                b.U32((uint)i + 1);
                b.U32(chunks[i].Frames);
                b.U32((uint)chunks[i].Format + 1);
            }
        }));
        stbl.Put(FullBox("stsz", 0, 0, b =>
        {
            b.U32(0);
            b.U32((uint)frames.Count);
            foreach (var frame in frames) b.U32((uint)frame.Size);
        }));
        var far = chunks[^1].Offset > uint.MaxValue;
        stbl.Put(FullBox(far ? "co64" : "stco", 0, 0, b =>
        {
            b.U32((uint)chunks.Count);
            foreach (var chunk in chunks) b.Number(chunk.Offset, far);
        }));
    });

    private static byte[] SampleEntry(PictureFormat format) => Box("avc1", b =>
    {
        b.Zero(6);
        b.U16(1); // data reference
        b.Zero(16);
        b.U16((ushort)format.Width);
        b.U16((ushort)format.Height);
        b.U32(0x00480000); // 72 dpi
        b.U32(0x00480000);
        b.U32(0);
        b.U16(1); // frames per sample
        b.Zero(32); // compressor name
        b.U16(24); // depth
        b.U16(0xFFFF);
        b.Put(Box("avcC", c =>
        {
            c.U8(1);
            c.Put(format.Sps.AsSpan(1, 3)); // profile, constraints, level
            c.U8(0xFF); // 4-byte lengths
            c.U8(0xE1); // 1 SPS
            c.U16((ushort)format.Sps.Length);
            c.Put(format.Sps);
            c.U8(1);
            c.U16((ushort)format.Pps.Length);
            c.Put(format.Pps);
            if (format.Sps[1] is 100 or 110 or 122 or 144)
            {
                // The encoders get NV12: 4:2:0, 8 bits.
                c.Put(new byte[] { 0xFD, 0xF8, 0xF8, 0 });
            }
        }));
        // What the encoders are fed (I420Converter): BT.601 matrix, limited range. Without this a
        // player takes a picture of this size for BT.709 and shows the colors slightly off.
        b.Put(Box("colr", c =>
        {
            c.Text("nclx");
            c.U16(1); // primaries: BT.709 (as sRGB)
            c.U16(1); // transfer: BT.709
            c.U16(6); // matrix: BT.601
            c.U8(0); // limited range
        }));
    });

    /// <summary>These need the 64-bit version of a box (a 32-bit length ends after 13 hours).</summary>
    private static byte LongTimes(long created, long duration) => (byte)(created > uint.MaxValue || duration >= uint.MaxValue ? 1 : 0);

    private static void Times(BoxWriter b, long created, uint timescale, long duration)
    {
        var wide = LongTimes(created, duration);
        b.Number(created, wide);
        b.Number(created, wide);
        b.U32(timescale);
        b.Number(duration, wide);
    }

    private static void Matrix(BoxWriter b)
    {
        foreach (var value in new uint[] { 0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x40000000 }) b.U32(value);
    }

    private static byte[] FullBox(string type, byte version, uint flags, Action<BoxWriter> content) => Box(type, b =>
    {
        b.U32((uint)version << 24 | flags);
        content(b);
    });

    private static byte[] Box(string type, Action<BoxWriter> content)
    {
        var box = new BoxWriter();
        box.U32(0);
        box.Text(type);
        content(box);
        return box.Finish();
    }

    private sealed class BoxWriter
    {
        private readonly MemoryStream _stream = new();

        public void U8(byte value) => _stream.WriteByte(value);

        public void U16(ushort value)
        {
            Span<byte> bytes = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
            _stream.Write(bytes);
        }

        public void U32(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            _stream.Write(bytes);
        }

        public void Number(long value, byte version) => Number(value, version == 1);

        public void Number(long value, bool wide)
        {
            if (wide) U32((uint)(value >> 32));
            U32((uint)value);
        }

        public void Text(string value) => _stream.Write(Encoding.ASCII.GetBytes(value));

        public void Zero(int count) => _stream.Write(new byte[count]);

        public void Put(ReadOnlySpan<byte> bytes) => _stream.Write(bytes);

        public byte[] Finish()
        {
            var bytes = _stream.ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)bytes.Length);
            return bytes;
        }
    }
}
