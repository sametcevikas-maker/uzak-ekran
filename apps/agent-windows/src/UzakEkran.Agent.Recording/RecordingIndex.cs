using System.Text;

namespace UzakEkran.Agent.Recording;

/// <summary>A picture format in a recording: the first one, or a change of size within it.</summary>
/// <param name="Width">Picture width.</param>
/// <param name="Height">Picture height.</param>
/// <param name="Sps">H.264 sequence parameter set; empty for VP8.</param>
/// <param name="Pps">H.264 picture parameter set; empty for VP8.</param>
internal sealed record PictureFormat(int Width, int Height, byte[] Sps, byte[] Pps)
{
    public bool Same(PictureFormat other) =>
        Width == other.Width && Height == other.Height && Sps.AsSpan().SequenceEqual(other.Sps) && Pps.AsSpan().SequenceEqual(other.Pps);
}

/// <param name="End">Where the frame ends in the media file.</param>
/// <param name="Size">Its size there.</param>
/// <param name="Time">When to show it, in 1/90000 s from the start.</param>
/// <param name="Key">It can be decoded by itself.</param>
/// <param name="Format">Which of <see cref="RecordingIndex.Formats"/> it has.</param>
internal readonly record struct FrameEntry(long End, int Size, long Time, bool Key, int Format);

/// <param name="Start">Where the WebM cluster starts in the media file.</param>
/// <param name="Time">The time of its first frame, in 1/90000 s.</param>
internal readonly record struct ClusterEntry(long Start, long Time);

/// <summary>
/// What a player needs to know about a recording besides the pictures. The media file is only
/// appended to while recording, and this is written beside it, so that a recording cut short by a
/// crash or a power cut can be finished at the agent's next start just as one that was stopped.
/// </summary>
internal sealed class RecordingIndex
{
    private const uint Magic = 0x315A5243; // "CRZ1"
    private const byte FormatRecord = 1;
    private const byte FrameRecord = 2;
    private const byte ClusterRecord = 3;

    public required string Codec { get; init; }
    public required DateTime StartedAt { get; init; }
    public List<PictureFormat> Formats { get; } = new();
    public List<FrameEntry> Frames { get; } = new();
    public List<ClusterEntry> Clusters { get; } = new();

    /// <summary>
    /// Reads the index of a media file of <paramref name="mediaLength"/> bytes, up to the last
    /// frame that is whole in both. Null when it is not an index.
    /// </summary>
    public static RecordingIndex? Load(string path, long mediaLength)
    {
        using var reader = new BinaryReader(new BufferedStream(File.OpenRead(path), 1 << 16), Encoding.UTF8);
        try
        {
            if (reader.ReadUInt32() != Magic) return null;
            var index = new RecordingIndex { StartedAt = new DateTime(reader.ReadInt64(), DateTimeKind.Utc), Codec = reader.ReadString() };
            index.ReadRecords(reader, mediaLength);
            return index;
        }
        catch (Exception ex) when (ex is EndOfStreamException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private void ReadRecords(BinaryReader reader, long mediaLength)
    {
        try
        {
            while (true)
            {
                switch (reader.ReadByte())
                {
                    case FormatRecord:
                        Formats.Add(new PictureFormat(reader.ReadInt32(), reader.ReadInt32(), ReadBytes(reader), ReadBytes(reader)));
                        break;
                    case FrameRecord:
                        var frame = new FrameEntry(reader.ReadInt64(), reader.ReadInt32(), reader.ReadInt64(), reader.ReadBoolean(), Formats.Count - 1);
                        if (frame.End > mediaLength || frame.Format < 0) return;
                        Frames.Add(frame);
                        break;
                    case ClusterRecord:
                        Clusters.Add(new ClusterEntry(reader.ReadInt64(), reader.ReadInt64()));
                        break;
                    default:
                        return;
                }
            }
        }
        catch (EndOfStreamException)
        {
            // The end, or a record that was being written when the agent stopped.
        }
    }

    private static byte[] ReadBytes(BinaryReader reader)
    {
        var length = reader.ReadUInt16();
        var bytes = reader.ReadBytes(length);
        return bytes.Length == length ? bytes : throw new EndOfStreamException();
    }

    internal sealed class Writer : IDisposable
    {
        private readonly BinaryWriter _writer;

        public Writer(Stream stream, string codec, DateTime startedAt)
        {
            _writer = new BinaryWriter(stream, Encoding.UTF8);
            _writer.Write(Magic);
            _writer.Write(startedAt.Ticks);
            _writer.Write(codec);
        }

        public void Format(PictureFormat format)
        {
            _writer.Write(FormatRecord);
            _writer.Write(format.Width);
            _writer.Write(format.Height);
            WriteBytes(format.Sps);
            WriteBytes(format.Pps);
        }

        public void Frame(long end, int size, long time, bool key)
        {
            _writer.Write(FrameRecord);
            _writer.Write(end);
            _writer.Write(size);
            _writer.Write(time);
            _writer.Write(key);
        }

        public void Cluster(long start, long time)
        {
            _writer.Write(ClusterRecord);
            _writer.Write(start);
            _writer.Write(time);
        }

        private void WriteBytes(byte[] bytes)
        {
            _writer.Write(checked((ushort)bytes.Length));
            _writer.Write(bytes);
        }

        public void Flush() => _writer.Flush();

        public void Dispose() => _writer.Dispose();
    }
}
