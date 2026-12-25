using System.Buffers.Binary;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Recording;
using Xunit;

namespace UzakEkran.Agent.Tests;

/// <summary>Recording what the panel is sent (docs/adr/009).</summary>
public sealed class RecordingTests : IDisposable
{
    // From x264, Baseline.
    private static readonly byte[] Sps1280x720 = Convert.FromHexString("6742c01fda014016ec0440000003004000000f03c60ca8");
    private static readonly byte[] Sps1366x768 = Convert.FromHexString("6742c020da01581879bc05a810102a000003000200000300781e306540");
    private static readonly byte[] Pps = Convert.FromHexString("68ce0fc8");
    private const uint FrameTime = 3000; // 30 a second

    private readonly string _dir = Directory.CreateTempSubdirectory("uzek-kayit-").FullName;
    private long _nowMs;
    private long _free = long.MaxValue;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static byte[] AnnexB(params byte[][] nals) => nals.SelectMany(n => new byte[] { 0, 0, 0, 1 }.Concat(n)).ToArray();

    private static byte[] Key(byte[] sps, byte tag) => AnnexB(sps, Pps, new byte[] { 0x65, tag, 0x80 });

    private static byte[] Delta(byte tag) => AnnexB(new byte[] { 0x41, tag, 0x80 });

    /// <summary>A frame as MP4 holds it: lengths instead of start codes.</summary>
    private static byte[] WithLengths(params byte[][] nals) => nals.SelectMany(n => new byte[] { 0, 0, 0, (byte)n.Length }.Concat(n)).ToArray();

    private static byte[] Vp8Key(int width, int height, byte tag) =>
        new byte[] { 0x10, 0, 0, 0x9D, 0x01, 0x2A, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), tag };

    private static byte[] Vp8Delta(byte tag) => new byte[] { 0x11, 0, 0, tag };

    private SessionRecorder Recorder() =>
        new(_dir, NullLogger<SessionRecorder>.Instance, () => TimeSpan.FromMilliseconds(Interlocked.Read(ref _nowMs)), _ => Interlocked.Read(ref _free));

    private RecordingLibrary Library() =>
        new(Options.Create(new RecordingConfig { RecordingDirectory = _dir }), NullLogger<RecordingLibrary>.Instance);

    private static async Task<RecordingState> UntilAsync(SessionRecorder recorder, Func<RecordingState, bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var state = recorder.State;
            if (condition(state)) return state;
            Assert.True(DateTime.UtcNow < deadline, $"still {state}");
            await Task.Delay(10);
        }
    }

    private byte[] Media(RecordingInfo info) => Library().Read(info.Id, 0, int.MaxValue)!;

    [Fact]
    public async Task ARecording_IsAnMp4WithTheFramesFromTheFirstKeyframeOn()
    {
        using var recorder = Recorder();
        Assert.Equal(new RecordingState(0, false, false, 0), recorder.State);

        recorder.AddFrame("h264", Key(Sps1280x720, 9), FrameTime); // before the start: not recorded
        recorder.Start();
        recorder.AddFrame("h264", Delta(1), FrameTime); // cannot be decoded by itself
        recorder.AddFrame("h264", Key(Sps1280x720, 2), FrameTime);
        recorder.AddFrame("h264", Delta(3), FrameTime);
        recorder.AddFrame("h264", Delta(4), 2 * FrameTime);
        var running = await UntilAsync(recorder, s => s.ElapsedMs == 100);
        Assert.Equal((1, true, true), (running.Number, running.On, running.Running));
        Interlocked.Add(ref _nowMs, 500); // the last picture stands still
        recorder.Stop();
        recorder.AddFrame("h264", Delta(5), FrameTime);

        var ended = await UntilAsync(recorder, s => !s.On);
        var info = Assert.Single(Library().List());
        Assert.Equal(new RecordingState(1, false, false, 600, RecordingEnd.Stopped, info.Id), ended);
        Assert.Equal((600, 1280, 720, "video/mp4"), (info.DurationMs, info.Width, info.Height, info.MimeType));
        Assert.InRange(DateTime.UtcNow - info.StartedAt, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        Assert.Equal(new[] { info.Id + ".json", info.Id + ".mp4" }, Directory.GetFiles(_dir).Select(Path.GetFileName).Order());

        var movie = new Mp4(Media(info));
        Assert.Equal(info.SizeBytes, movie.Bytes.Length);
        Assert.Equal(new[] { (1280, 720) }, movie.Sizes);
        Assert.Equal(
            new[]
            {
                (WithLengths(Sps1280x720, Pps, new byte[] { 0x65, 2, 0x80 }), 3000u, true, 1),
                (WithLengths(new byte[] { 0x41, 3, 0x80 }), 6000u, false, 1),
                (WithLengths(new byte[] { 0x41, 4, 0x80 }), 45000u, false, 1),
            },
            movie.Samples);
    }

    [Fact]
    public async Task AScreenThatChangesItsSize_StaysInOneFile()
    {
        using var recorder = Recorder();
        recorder.Start();
        recorder.AddFrame("h264", Key(Sps1280x720, 1), 0);
        recorder.AddFrame("h264", Delta(2), FrameTime);
        recorder.AddFrame("h264", Key(Sps1366x768, 3), FrameTime);
        recorder.AddFrame("h264", Key(Sps1366x768, 4), FrameTime);
        recorder.Stop();
        await UntilAsync(recorder, s => !s.On && s.Number == 1);

        var movie = new Mp4(Media(Assert.Single(Library().List())));
        Assert.Equal(new[] { (1280, 720), (1366, 768) }, movie.Sizes);
        Assert.Equal(new[] { 1, 1, 2, 2 }, movie.Samples.Select(s => s.Format));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, movie.Samples.Select(s => s.Data[^2]));
    }

    [Fact]
    public async Task Vp8_IsAWebM()
    {
        using var recorder = Recorder();
        recorder.Start();
        recorder.AddFrame("vp8", Vp8Key(1366, 768, 1), 0);
        recorder.AddFrame("vp8", Vp8Delta(2), FrameTime);
        recorder.AddFrame("vp8", Vp8Delta(3), 40 * 90_000); // farther than a block's time reaches
        recorder.AddFrame("vp8", Vp8Key(1366, 768, 4), FrameTime);
        recorder.Stop();
        await UntilAsync(recorder, s => !s.On && s.Number == 1);

        var info = Assert.Single(Library().List());
        Assert.Equal((40_066, 1366, 768, "video/webm"), (info.DurationMs, info.Width, info.Height, info.MimeType));
        var movie = new WebM(Media(info));
        Assert.Equal((1366, 768, 40_067), (movie.Width, movie.Height, Math.Round(movie.DurationMs)));
        Assert.Equal(
            new[] { (Vp8Key(1366, 768, 1), 0L, true), (Vp8Delta(2), 33, false), (Vp8Delta(3), 40_033, false), (Vp8Key(1366, 768, 4), 40_066, true) },
            movie.Blocks);
        Assert.Equal(new[] { 0L, 40_066 }, movie.Cues); // each points to a cluster with that time
    }

    [Fact]
    public async Task WithoutAViewer_ItPausesAndThenEnds()
    {
        using var recorder = Recorder();
        recorder.Start();
        recorder.AddFrame("h264", Key(Sps1280x720, 1), 0);
        await UntilAsync(recorder, s => s.Running);

        Interlocked.Exchange(ref _nowMs, 100_000);
        var paused = await UntilAsync(recorder, s => !s.Running);
        Assert.Equal((true, 3000), (paused.On, paused.ElapsedMs));

        // The viewer is back: the time without one is left out.
        recorder.AddFrame("h264", Key(Sps1280x720, 2), 0);
        await UntilAsync(recorder, s => s.Running);
        recorder.AddFrame("h264", Delta(3), FrameTime);
        await UntilAsync(recorder, s => s.ElapsedMs == 3033);

        Interlocked.Exchange(ref _nowMs, 221_000);
        var ended = await UntilAsync(recorder, s => !s.On);
        Assert.Equal((RecordingEnd.NoViewer, 6033), (ended.End, ended.ElapsedMs));
        Assert.Equal(6033, Assert.Single(Library().List()).DurationMs);
    }

    [Fact]
    public async Task AnotherCodec_GoesOnInASecondFile()
    {
        using var recorder = Recorder();
        recorder.Start();
        recorder.AddFrame("h264", Key(Sps1280x720, 1), 0);
        recorder.AddFrame("vp8", Vp8Key(1280, 720, 2), 0);
        recorder.Stop();
        var ended = await UntilAsync(recorder, s => !s.On && s.Number == 1);

        var list = Library().List();
        Assert.Equal(new[] { "video/mp4", "video/webm" }, list.Select(r => r.MimeType).Order());
        Assert.Equal(list.Single(r => r.MimeType == "video/webm").Id, ended.Saved);
    }

    [Fact]
    public async Task AFullDisk_EndsIt()
    {
        using var recorder = Recorder();
        recorder.Start();
        recorder.AddFrame("h264", Key(Sps1280x720, 1), 0);
        await UntilAsync(recorder, s => s.Running);
        Interlocked.Exchange(ref _free, SessionRecorder.MinFreeBytes - 1);
        Interlocked.Exchange(ref _nowMs, 5_500);
        var ended = await UntilAsync(recorder, s => !s.On);
        Assert.Equal(RecordingEnd.DiskFull, ended.End);
        Assert.Equal(ended.Saved, Assert.Single(Library().List()).Id);

        recorder.Start(); // still full
        ended = await UntilAsync(recorder, s => !s.On && s.Number == 2);
        Assert.Equal((RecordingEnd.DiskFull, null), (ended.End, ended.Saved));
    }

    [Fact]
    public async Task ACodecThatCannotBeRecorded_FailsWithoutAFile()
    {
        using var recorder = Recorder();
        recorder.Start();
        recorder.AddFrame("av1", new byte[] { 1 }, 0);
        var ended = await UntilAsync(recorder, s => !s.On && s.Number == 1);
        Assert.Equal((RecordingEnd.Failed, null), (ended.End, ended.Saved));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task StoppedBeforeTheFirstPicture_LeavesNothing()
    {
        using var recorder = Recorder();
        recorder.Start();
        recorder.Stop();
        var ended = await UntilAsync(recorder, s => !s.On && s.Number == 1);
        Assert.Equal((RecordingEnd.Stopped, null), (ended.End, ended.Saved));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task ClosingTheAgent_SavesTheRecording()
    {
        var recorder = Recorder();
        recorder.Start();
        recorder.AddFrame("h264", Key(Sps1280x720, 1), 0);
        await UntilAsync(recorder, s => s.Running);
        recorder.Dispose();
        Assert.Equal(RecordingEnd.AgentClosed, recorder.State.End);
        Assert.Single(Library().List());
        recorder.Start(); // too late, and harmless
        recorder.Stop();
    }

    [Theory]
    [InlineData("h264")]
    [InlineData("vp8")]
    public async Task ARecordingThatACrashCutShort_IsFinishedAtTheNextStart(string codec)
    {
        var h264 = codec == "h264";
        var file = RecordingFile.Create(_dir, codec, new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc))!;
        Assert.True(file.Add(h264 ? Key(Sps1280x720, 1) : Vp8Key(1280, 720, 1), 0));
        Assert.True(file.Add(h264 ? Delta(2) : Vp8Delta(2), FrameTime));
        Assert.True(file.Add(h264 ? Delta(3) : Vp8Delta(3), 2 * FrameTime));
        file.Dispose();
        // The power went while the last frame was on its way to the disk.
        var media = Directory.GetFiles(_dir, "*.part").Single();
        using (var stream = File.OpenWrite(media)) stream.SetLength(stream.Length - 1);
        Assert.Empty(Library().List());

        using var recorder = Recorder();
        recorder.Start();
        await UntilAsync(recorder, s => s.On); // which comes after the leftovers

        var info = Assert.Single(Library().List());
        Assert.Equal(("20261225-100000", 66), (info.Id, info.DurationMs));
        Assert.Equal(2, h264 ? new Mp4(Media(info)).Samples.Count : new WebM(Media(info)).Blocks.Count);
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
        Assert.Empty(Directory.GetFiles(_dir, "*.idx"));
    }

    [Fact]
    public void TheLibrary_ReadsAndDeletesOnlyRecordings()
    {
        var file = RecordingFile.Create(_dir, "h264", new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc))!;
        file.Add(Key(Sps1280x720, 1), 0);
        var info = file.Finish(FrameTime)!;
        File.WriteAllText(Path.Combine(_dir, "secret.json"), "{}");
        File.WriteAllText(Path.Combine(_dir, "20261225-100001.json"), "not json");
        var outside = Path.GetFileName(_dir) + ".mp4";
        var library = Library();

        Assert.Equal(info, Assert.Single(library.List()));
        Assert.Equal("ftyp", Encoding.ASCII.GetString(library.Read(info.Id, 4, 4)!));
        Assert.Equal(1, library.Read(info.Id, info.SizeBytes - 1, 100)!.Length);
        Assert.Empty(library.Read(info.Id, info.SizeBytes, 100)!);
        foreach (var id in new[] { "secret", "20261225-100001", "../" + outside, "20261225-100000.mp4", "20261225-100000\n", "", "..\\x" })
        {
            Assert.Null(library.Read(id, 0, 10));
            Assert.False(library.Delete(id));
        }

        Assert.True(library.Delete(info.Id));
        Assert.Empty(library.List());
        Assert.False(File.Exists(Path.Combine(_dir, info.Id + ".mp4")));
        Assert.True(File.Exists(Path.Combine(_dir, "secret.json")));
    }

    /// <summary>Reads back the frames of an MP4 the way a player finds them.</summary>
    private sealed class Mp4
    {
        public byte[] Bytes { get; }
        public List<(int Width, int Height)> Sizes { get; } = new();
        public List<(byte[] Data, uint Duration, bool Key, int Format)> Samples { get; } = new();

        public Mp4(byte[] bytes)
        {
            Bytes = bytes;
            Assert.Equal(new[] { "ftyp", "mdat", "moov" }, Boxes(0, bytes.Length).Select(b => b.Type));
            var table = Find("moov", "trak", "mdia", "minf", "stbl");
            var boxes = Boxes(table.Start, table.End).ToDictionary(b => b.Type, b => b.Start + 4);

            foreach (var entry in Boxes(boxes["stsd"] + 4, Boxes(table.Start, table.End).Single(b => b.Type == "stsd").End))
            {
                Assert.Equal("avc1", entry.Type);
                Sizes.Add((BinaryPrimitives.ReadUInt16BigEndian(Bytes.AsSpan(entry.Start + 24)), BinaryPrimitives.ReadUInt16BigEndian(Bytes.AsSpan(entry.Start + 26))));
            }
            var durations = Enumerable.Range(0, U32(boxes["stts"])).SelectMany(i =>
                Enumerable.Repeat((uint)U32(boxes["stts"] + 8 + 8 * i), U32(boxes["stts"] + 4 + 8 * i))).ToList();
            var keys = Enumerable.Range(0, U32(boxes["stss"])).Select(i => U32(boxes["stss"] + 4 + 4 * i)).ToHashSet();
            var runs = Enumerable.Range(0, U32(boxes["stsc"])).Select(i => boxes["stsc"] + 4 + 12 * i)
                .Select(p => (FirstChunk: U32(p), Count: U32(p + 4), Format: U32(p + 8))).ToList();
            var sample = 0;
            for (var chunk = 1; chunk <= U32(boxes["stco"]); chunk++)
            {
                var offset = U32(boxes["stco"] + 4 * chunk);
                var run = runs.Last(r => r.FirstChunk <= chunk);
                for (var i = 0; i < run.Count; i++, sample++)
                {
                    var size = U32(boxes["stsz"] + 8 + 4 * sample);
                    Samples.Add((Bytes[offset..(offset + size)], durations[sample], keys.Contains(sample + 1), run.Format));
                    offset += size;
                }
            }
            Assert.Equal(U32(boxes["stsz"] + 4), sample);
            Assert.Equal(durations.Count, sample);
        }

        private int U32(int at) => BinaryPrimitives.ReadInt32BigEndian(Bytes.AsSpan(at));

        private (int Start, int End) Find(params string[] path)
        {
            var (start, end) = (0, Bytes.Length);
            foreach (var type in path)
            {
                var box = Boxes(start, end).Single(b => b.Type == type);
                (start, end) = (box.Start, box.End);
            }
            return (start, end);
        }

        private List<(string Type, int Start, int End)> Boxes(int start, int end)
        {
            var boxes = new List<(string, int, int)>();
            for (var at = start; at < end;)
            {
                var size = U32(at);
                var header = 8;
                if (size == 1) (size, header) = ((int)BinaryPrimitives.ReadInt64BigEndian(Bytes.AsSpan(at + 8)), 16);
                Assert.InRange(size, header, end - at);
                boxes.Add((Encoding.ASCII.GetString(Bytes, at + 4, 4), at + header, at + size));
                at += size;
            }
            return boxes;
        }
    }

    /// <summary>Reads back the frames of a WebM and follows its seek table.</summary>
    private sealed class WebM
    {
        private readonly byte[] _bytes;

        public int Width { get; }
        public int Height { get; }
        public double DurationMs { get; }
        public List<(byte[] Data, long Ms, bool Key)> Blocks { get; } = new();
        public List<long> Cues { get; } = new();

        public WebM(byte[] bytes)
        {
            _bytes = bytes;
            var top = Elements(0, bytes.Length);
            Assert.Equal(new uint[] { 0x1A45DFA3, 0x18538067 }, top.Select(e => e.Id));
            var segment = top[1];
            var parts = Elements(segment.Start, segment.End);
            foreach (var seek in Elements(parts[0].Start, parts[0].End))
            {
                var fields = Elements(seek.Start, seek.End);
                var id = fields[0];
                var target = segment.Start + (int)Number(fields[1]);
                Assert.Equal(_bytes[id.Start..id.End], _bytes[target..(target + id.End - id.Start)]);
            }
            var info = parts.Single(e => e.Id == 0x1549A966);
            var duration = Elements(info.Start, info.End).Single(e => e.Id == 0x4489);
            DurationMs = BitConverter.Int64BitsToDouble(Number(duration));
            var tracks = parts.Single(e => e.Id == 0x1654AE6B);
            var track = Elements(tracks.Start, tracks.End).Single();
            var video = Elements(track.Start, track.End).Single(e => e.Id == 0xE0);
            Width = (int)Number(Elements(video.Start, video.End).Single(e => e.Id == 0xB0));
            Height = (int)Number(Elements(video.Start, video.End).Single(e => e.Id == 0xBA));

            foreach (var cluster in parts.Where(e => e.Id == 0x1F43B675))
            {
                var elements = Elements(cluster.Start, cluster.End);
                var time = Number(elements[0]);
                foreach (var block in elements.Skip(1))
                {
                    Assert.Equal((0xA3u, (byte)0x81), (block.Id, _bytes[block.Start]));
                    var offset = BinaryPrimitives.ReadInt16BigEndian(_bytes.AsSpan(block.Start + 1));
                    Blocks.Add((_bytes[(block.Start + 4)..block.End], time + offset, _bytes[block.Start + 3] == 0x80));
                }
            }

            var cues = parts.Single(e => e.Id == 0x1C53BB6B);
            foreach (var cue in Elements(cues.Start, cues.End))
            {
                var fields = Elements(cue.Start, cue.End);
                var position = Number(Elements(fields[1].Start, fields[1].End).Single(e => e.Id == 0xF1));
                var cluster = parts.Single(e => e.Id == 0x1F43B675 && e.At == segment.Start + position);
                Assert.Equal(Number(fields[0]), Number(Elements(cluster.Start, cluster.End)[0]));
                Cues.Add(Number(fields[0]));
            }
        }

        private long Number((uint Id, int At, int Start, int End) element)
        {
            Assert.Equal(8, element.End - element.Start);
            return BinaryPrimitives.ReadInt64BigEndian(_bytes.AsSpan(element.Start));
        }

        private List<(uint Id, int At, int Start, int End)> Elements(int start, int end)
        {
            var elements = new List<(uint, int, int, int)>();
            for (var at = start; at < end;)
            {
                var idLength = System.Numerics.BitOperations.LeadingZeroCount((uint)_bytes[at]) - 23;
                var id = _bytes.AsSpan(at, idLength).ToArray().Aggregate(0u, (n, b) => n << 8 | b);
                Assert.Equal(1, _bytes[at + idLength]); // a size in 8 bytes
                var size = BinaryPrimitives.ReadInt64BigEndian(_bytes.AsSpan(at + idLength)) & 0xFFFFFFFFFFFFFF;
                var content = at + idLength + 8;
                Assert.InRange(size, 0, end - content);
                elements.Add((id, at, content, content + (int)size));
                at = content + (int)size;
            }
            return elements;
        }
    }
}
