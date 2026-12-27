using System.Media;

namespace UzakEkran.Agent.Desktop;

/// <summary>
/// Rings from the program itself: a page that nobody has touched since Windows started
/// may be kept silent by the browser. The notes are those of apps/panel/src/lib/ringtone.ts.
/// </summary>
internal sealed class Ringtone : IDisposable
{
    private const int Rate = 22050;
    private static readonly (double Start, double Length, double Frequency)[] Notes =
        [(0, 0.18, 660), (0.2, 0.18, 880), (0.4, 0.3, 990), (0.9, 0.18, 660), (1.1, 0.18, 880), (1.3, 0.3, 990)];

    private readonly SoundPlayer _player = new(new MemoryStream(Wave(3, 0.25)));

    public void Start() => _player.PlayLooping();

    public void Stop() => _player.Stop();

    public void Dispose() => _player.Dispose();

    /// <summary>One round of the ring as a .wav file, 16 bits, one channel.</summary>
    internal static byte[] Wave(double seconds, double volume)
    {
        var samples = new short[(int)(seconds * Rate)];
        foreach (var (start, length, frequency) in Notes)
        {
            var count = (int)(length * Rate);
            for (var i = 0; i < count; i++)
            {
                var t = (double)i / Rate;
                var loud = Math.Min(1, Math.Min(t / 0.02, (length - t) / 0.05)); // no click at either end
                samples[(int)(start * Rate) + i] = (short)(Math.Sin(2 * Math.PI * frequency * t) * loud * volume * short.MaxValue);
            }
        }
        var bytes = samples.Length * 2;
        using var file = new MemoryStream();
        using var w = new BinaryWriter(file);
        w.Write("RIFF"u8);
        w.Write(36 + bytes);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(Rate);
        w.Write(Rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(bytes);
        foreach (var sample in samples) w.Write(sample);
        w.Flush();
        return file.ToArray();
    }
}
