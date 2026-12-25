using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

/// <summary>The control plane's questions about the recordings on this computer (docs/adr/009).</summary>
public class RecordingRequestsTests
{
    private static async Task<(string Request, string Type, string Body)> AskAsync(string request, IRecordingLibrary? library = null)
    {
        var control = new ControlPlane();
        var requests = new RecordingRequests(library ?? new FakeLibrary(), new HttpClient(control), _ => Task.FromResult<string?>("node-token"), NullLogger.Instance);
        using var json = JsonDocument.Parse(request);
        await requests.HandleAsync(json.RootElement, "http://control-plane.test/");
        return Assert.Single(control.Answers);
    }

    [Fact]
    public async Task List()
    {
        var (request, type, body) = await AskAsync("""{"id":"q1","op":"list"}""");
        Assert.Equal("POST http://control-plane.test/api/v1/recordings/answers/q1 Bearer node-token", request);
        Assert.Equal("application/json", type);
        Assert.Equal(
            """[{"id":"20261225-100000","startedAt":"2026-12-25T10:00:00Z","durationMs":61000,"sizeBytes":5000000000,"width":1280,"height":720,"type":"video/mp4"}]""",
            body);
    }

    [Fact]
    public async Task Read() =>
        Assert.Equal(
            ("POST http://control-plane.test/api/v1/recordings/answers/q2 Bearer node-token", "application/octet-stream", "20261225-100000 4999999990 10"),
            await AskAsync("""{"id":"q2","op":"read","recording":"20261225-100000","offset":4999999990,"length":10}"""));

    [Theory]
    [InlineData("""{"id":"q","op":"delete","recording":"20261225-100000"}""", "")]
    [InlineData("""{"id":"q","op":"delete","recording":"20260101-000000"}""", "?error=not_found")]
    [InlineData("""{"id":"q","op":"read","recording":"20260101-000000","offset":0,"length":10}""", "?error=not_found")]
    [InlineData("""{"id":"q","op":"copy"}""", "?error=unknown_request")]
    public async Task ErrorsAreNamed(string request, string query)
    {
        var (answer, _, body) = await AskAsync(request);
        Assert.Equal($"POST http://control-plane.test/api/v1/recordings/answers/q{query} Bearer node-token", answer);
        Assert.Empty(body);
    }

    [Fact]
    public async Task AFileInUse_IsAnError()
    {
        var (answer, _, _) = await AskAsync("""{"id":"q","op":"delete","recording":"x"}""", new FakeLibrary { Problem = new IOException("in use") });
        Assert.Contains("?error=failed ", answer);
    }

    private sealed class FakeLibrary : IRecordingLibrary
    {
        private const string Known = "20261225-100000";

        public Exception? Problem { get; init; }

        public IReadOnlyList<RecordingInfo> List() => new[]
        {
            new RecordingInfo
            {
                Id = Known, StartedAt = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc), DurationMs = 61_000,
                Width = 1280, Height = 720, MimeType = "video/mp4", SizeBytes = 5_000_000_000,
            },
        };

        public bool Delete(string id) => Problem != null ? throw Problem : id == Known;

        public byte[]? Read(string id, long offset, int length) => id == Known ? Encoding.UTF8.GetBytes($"{id} {offset} {length}") : null;
    }

    private sealed class ControlPlane : HttpMessageHandler
    {
        public List<(string Request, string Type, string Body)> Answers { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Answers.Add(($"{request.Method} {request.RequestUri} {request.Headers.Authorization}",
                request.Content!.Headers.ContentType!.ToString(), await request.Content.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}
