using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Recording;

/// <summary>The finished recordings in <see cref="RecordingConfig.RecordingDirectory"/>.</summary>
public sealed partial class RecordingLibrary : IRecordingLibrary
{
    private readonly string _folder;
    private readonly ILogger<RecordingLibrary> _logger;

    /// <summary>Creates the library.</summary>
    public RecordingLibrary(IOptions<RecordingConfig> config, ILogger<RecordingLibrary> logger)
    {
        _folder = config.Value.RecordingDirectory;
        _logger = logger;
    }

    // Ids come from the panel and become part of a path.
    [GeneratedRegex(@"^\d{8}-\d{6}(-\d{1,4})?\z", RegexOptions.CultureInvariant | RegexOptions.ECMAScript)]
    private static partial Regex ValidId();

    /// <inheritdoc />
    public IReadOnlyList<RecordingInfo> List()
    {
        if (!Directory.Exists(_folder)) return Array.Empty<RecordingInfo>();
        return RecordingFile.InfoPaths(_folder)
            .Select(path => Find(Path.GetFileNameWithoutExtension(path)))
            .OfType<RecordingInfo>()
            .OrderByDescending(r => r.StartedAt)
            .ToList();
    }

    private RecordingInfo? Find(string id)
    {
        if (!ValidId().IsMatch(id)) return null;
        try
        {
            var info = JsonSerializer.Deserialize<RecordingInfo>(File.ReadAllBytes(RecordingFile.InfoPath(_folder, id)));
            if (info == null || info.Id != id) return null;
            var file = new FileInfo(RecordingFile.MediaPath(_folder, info));
            return file.Exists ? info with { SizeBytes = file.Length } : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Could not read recording {Id}", id);
            return null;
        }
    }

    /// <inheritdoc />
    public bool Delete(string id)
    {
        var info = Find(id);
        if (info == null) return false;
        File.Delete(RecordingFile.MediaPath(_folder, info));
        File.Delete(RecordingFile.InfoPath(_folder, id));
        _logger.LogInformation("Recording {Id} deleted", id);
        return true;
    }

    /// <inheritdoc />
    public byte[]? Read(string id, long offset, int length)
    {
        var info = Find(id);
        if (info == null) return null;
        using var file = new FileStream(RecordingFile.MediaPath(_folder, info), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (offset < 0 || length <= 0 || offset >= file.Length) return Array.Empty<byte>();
        var bytes = new byte[Math.Min(length, file.Length - offset)];
        file.Position = offset;
        file.ReadExactly(bytes);
        return bytes;
    }
}
