namespace UzakEkran.Agent.Recording;

/// <summary>
/// A media file format. Everything that depends on what comes later (sizes, times, the seek
/// table) is written by <see cref="Finish"/> from the <see cref="RecordingIndex"/>.
/// </summary>
internal abstract class Container
{
    /// <summary>The clock of all times here, that of the video's RTP packets.</summary>
    public const int Clock = 90000;

    public abstract string Extension { get; }
    public abstract string MimeType { get; }

    /// <summary>The container for a codec, or null for one that cannot be recorded.</summary>
    public static Container? For(string codec) => codec.ToLowerInvariant() switch
    {
        "h264" => new Mp4Container(),
        "vp8" => new WebmContainer(),
        _ => null,
    };

    /// <summary>The frame can be decoded by itself.</summary>
    public abstract bool IsKeyFrame(ReadOnlySpan<byte> frame);

    /// <summary>What a keyframe says about the picture; null when it lacks that.</summary>
    public abstract PictureFormat? ReadFormat(ReadOnlySpan<byte> keyFrame);

    /// <summary>Writes the start of the file.</summary>
    public abstract void Begin(Stream media, PictureFormat format);

    /// <summary>Appends a frame.</summary>
    public abstract void Append(Stream media, RecordingIndex.Writer index, byte[] frame, bool key, long time);

    /// <summary>
    /// Makes a playable file of what <paramref name="index"/> lists; whatever is behind that is
    /// cut off. Can be repeated after a crash in the middle of it.
    /// </summary>
    public abstract void Finish(Stream media, RecordingIndex index, long endTime);
}
