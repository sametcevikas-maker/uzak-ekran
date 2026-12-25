using System.Globalization;
using System.Text.Json;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Recording;

/// <summary>
/// A recording being written. In its folder: "id.mp4.part" (or .webm.part) and "id.idx"; when it
/// is finished "id.mp4" and "id.json" (<see cref="RecordingInfo"/>).
/// </summary>
internal sealed class RecordingFile : IDisposable
{
    public const string PartExtension = ".part";
    private const string IndexExtension = ".idx";
    private const string InfoExtension = ".json";

    private readonly string _folder;
    private readonly Container _container;
    private readonly FileStream _media;
    private readonly RecordingIndex.Writer _index;
    private PictureFormat? _format;

    public string Id { get; }
    public string Codec { get; }

    /// <summary>It has at least one frame.</summary>
    public bool Started => _format != null;

    private RecordingFile(string folder, string id, string codec, Container container, FileStream media, RecordingIndex.Writer index)
    {
        (_folder, Id, Codec, _container, _media, _index) = (folder, id, codec, container, media, index);
    }

    /// <summary>Null when <paramref name="codec"/> cannot be recorded.</summary>
    public static RecordingFile? Create(string folder, string codec, DateTime startedAt)
    {
        var container = Container.For(codec);
        if (container == null) return null;

        var name = startedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        for (var n = 1; ; n++)
        {
            var id = n == 1 ? name : $"{name}-{n}";
            if (Directory.EnumerateFiles(folder, id + ".*").Any()) continue;
            var media = new FileStream(Path.Combine(folder, id + container.Extension + PartExtension), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
            try
            {
                var index = new FileStream(Path.Combine(folder, id + IndexExtension), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                return new RecordingFile(folder, id, codec, container, media, new RecordingIndex.Writer(index, codec, startedAt));
            }
            catch
            {
                media.Dispose();
                throw;
            }
        }
    }

    /// <summary>Appends a frame. False while the recording waits for a keyframe to start with.</summary>
    public bool Add(byte[] frame, long time)
    {
        var key = _container.IsKeyFrame(frame);
        if (key && _container.ReadFormat(frame) is { } format)
        {
            if (_format == null) _container.Begin(_media, format);
            if (_format == null || !_format.Same(format)) _index.Format(format);
            _format = format;
        }
        if (_format == null) return false;
        _container.Append(_media, _index, frame, key, time);
        return true;
    }

    /// <summary>Hands what was written so far to Windows, so that it survives a crash of the agent.</summary>
    public void Flush()
    {
        _media.Flush(); // first: the index must not list a frame the media lacks
        _index.Flush();
    }

    /// <summary>Closes the files and makes the recording playable. Null when it has no picture.</summary>
    public RecordingInfo? Finish(long endTime)
    {
        Dispose();
        return Finish(_folder, Id, endTime);
    }

    public void Dispose()
    {
        try
        {
            _media.Dispose(); // writes what is left, which a full disk refuses
        }
        finally
        {
            _index.Dispose();
        }
    }

    private static RecordingInfo? Finish(string folder, string id, long? endTime)
    {
        var indexPath = Path.Combine(folder, id + IndexExtension);
        var part = Directory.EnumerateFiles(folder, id + ".*" + PartExtension).FirstOrDefault();
        if (part == null)
        {
            // Finished already, but for this.
            File.Delete(indexPath);
            return null;
        }

        var index = RecordingIndex.Load(indexPath, new FileInfo(part).Length);
        var container = index == null ? null : Container.For(index.Codec);
        if (index == null || container == null || index.Frames.Count == 0)
        {
            File.Delete(part);
            File.Delete(indexPath);
            return null;
        }

        var end = endTime ?? index.Frames[^1].Time + Container.Clock / 30;
        using (var media = new FileStream(part, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1 << 16))
        {
            container.Finish(media, index, end);
        }
        var first = index.Formats[index.Frames[0].Format];
        var info = new RecordingInfo
        {
            Id = id,
            StartedAt = index.StartedAt,
            DurationMs = end * 1000 / Container.Clock,
            Width = first.Width,
            Height = first.Height,
            MimeType = container.MimeType,
            SizeBytes = new FileInfo(part).Length,
        };
        File.WriteAllBytes(Path.Combine(folder, id + InfoExtension), JsonSerializer.SerializeToUtf8Bytes(info));
        File.Move(part, Path.Combine(folder, id + container.Extension), overwrite: true);
        File.Delete(indexPath);
        return info;
    }

    /// <summary>
    /// Finishes the recordings that a crash or a power cut left behind; returns how many. One that
    /// another agent is writing is in use and stays.
    /// </summary>
    public static int FinishLeftovers(string folder, Action<string, Exception> failed)
    {
        if (!Directory.Exists(folder)) return 0;
        var finished = 0;
        foreach (var indexPath in Directory.GetFiles(folder, "*" + IndexExtension))
        {
            var id = Path.GetFileNameWithoutExtension(indexPath);
            try
            {
                using (new FileStream(indexPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                }
                if (Finish(folder, id, endTime: null) != null) finished++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed(id, ex);
            }
        }
        return finished;
    }

    /// <summary>The path of a finished recording's file.</summary>
    public static string MediaPath(string folder, RecordingInfo info) =>
        Path.Combine(folder, info.Id + (info.MimeType == "video/webm" ? ".webm" : ".mp4"));

    /// <summary>The path of its description.</summary>
    public static string InfoPath(string folder, string id) => Path.Combine(folder, id + InfoExtension);

    /// <summary>The descriptions of the finished recordings in a folder.</summary>
    public static IEnumerable<string> InfoPaths(string folder) => Directory.EnumerateFiles(folder, "*" + InfoExtension);
}
