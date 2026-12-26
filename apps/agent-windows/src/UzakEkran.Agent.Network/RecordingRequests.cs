using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Answers the control plane's questions about this computer's recordings (docs/adr/009). They
/// come over the signaling connection; the answers, which can be megabytes of video, go back in
/// HTTP requests of their own so that they do not hold up signaling.
/// </summary>
public sealed class RecordingRequests
{
    /// <summary>The control plane asks for less than this at a time.</summary>
    private const int MaxRead = 4 << 20;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly IRecordingLibrary _library;
    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string?>> _token;
    private readonly ILogger _logger;

    /// <param name="library">The recordings.</param>
    /// <param name="http">Client for the control plane.</param>
    /// <param name="token">This node's access token.</param>
    /// <param name="logger">Logger.</param>
    public RecordingRequests(IRecordingLibrary library, HttpClient http, Func<CancellationToken, Task<string?>> token, ILogger logger)
    {
        (_library, _http, _token, _logger) = (library, http, token, logger);
    }

    /// <summary>Handles the payload of a "recording-request" message.</summary>
    public async Task HandleAsync(JsonElement request, string controlPlaneUrl)
    {
        try
        {
            var id = request.GetProperty("id").GetString() ?? string.Empty;
            var (body, type, error) = await Task.Run(() => Answer(request));
            using var timeout = new CancellationTokenSource(Timeout);
            var url = $"{controlPlaneUrl.TrimEnd('/')}/api/v1/recordings/answers/{Uri.EscapeDataString(id)}";
            if (error != null) url += "?error=" + error;
            using var message = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
            message.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _token(timeout.Token));
            using var response = await _http.SendAsync(message, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                // 404: the viewer left before the answer.
                _logger.LogDebug("The control plane answered {Status} to a recording answer", (int)response.StatusCode);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not answer a question about the recordings");
        }
    }

    private (byte[] Body, string Type, string? Error) Answer(JsonElement request)
    {
        const string json = "application/json";
        try
        {
            var recording = request.TryGetProperty("recording", out var r) ? r.GetString() ?? string.Empty : string.Empty;
            switch (request.GetProperty("op").GetString())
            {
                case "list":
                    return (JsonSerializer.SerializeToUtf8Bytes(_library.List().Select(i => new
                    {
                        id = i.Id,
                        startedAt = i.StartedAt.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                        durationMs = i.DurationMs,
                        sizeBytes = i.SizeBytes,
                        width = i.Width,
                        height = i.Height,
                        type = i.MimeType,
                    })), json, null);
                case "delete":
                    return (Array.Empty<byte>(), json, _library.Delete(recording) ? null : "not_found");
                case "read":
                    var length = Math.Min(request.GetProperty("length").GetInt32(), MaxRead);
                    var bytes = _library.Read(recording, request.GetProperty("offset").GetInt64(), length);
                    return (bytes ?? Array.Empty<byte>(), "application/octet-stream", bytes == null ? "not_found" : null);
                default:
                    return (Array.Empty<byte>(), json, "unknown_request");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read or delete a recording");
            return (Array.Empty<byte>(), json, "failed");
        }
    }
}
