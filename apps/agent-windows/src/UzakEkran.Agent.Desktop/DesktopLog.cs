namespace UzakEkran.Agent.Desktop;

/// <summary>A small log file for this user; the last run's stays beside it.</summary>
internal sealed class DesktopLog
{
    private const int MaxLines = 2000;
    private readonly string? _path;
    private int _lines;

    public DesktopLog(string? path)
    {
        _path = path;
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path)) File.Move(path, Path.ChangeExtension(path, ".onceki.log"), overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _path = null;
        }
    }

    public void Write(string line)
    {
        if (_path is null || _lines++ > MaxLines) return;
        try
        {
            File.AppendAllText(_path, $"{DateTime.Now:s} {line}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A log is not worth stopping for.
        }
    }
}
