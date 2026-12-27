using System.Text.Json;

namespace UzakEkran.Agent.Desktop;

/// <summary>The panel's address: what somebody typed, or what the server says.</summary>
internal static class PanelAddress
{
    /// <summary>The addresses that <paramref name="typed"/> may mean, best first; empty if it is none.</summary>
    public static IReadOnlyList<Uri> Candidates(string typed)
    {
        typed = typed.Trim();
        if (typed.Length == 0 || typed.Any(char.IsWhiteSpace)) return [];
        var tries = typed.Contains("://") ? new[] { typed } : ["https://" + typed, "http://" + typed];
        return tries.Select(OriginOf).OfType<Uri>().ToList();
    }

    /// <summary>Scheme, host and port of an http or https address; null for anything else.</summary>
    public static Uri? OriginOf(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.Length > 0 && uri.Scheme is "http" or "https"
            ? new Uri(uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped))
            : null;

    public static bool IsAt(Uri origin, string? address) => origin.Equals(OriginOf(address));
}

/// <summary>Looks whether an address is an Uzak Ekran panel.</summary>
internal sealed class PanelFinder(HttpMessageHandler? handler = null)
{
    private readonly HttpClient _http = new(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 1 << 20 };

    /// <summary>
    /// The first of <paramref name="candidates"/> with a panel, or null. One without encryption
    /// is left for the https address its server gives: only there do the microphone and the camera work.
    /// </summary>
    public async Task<Uri?> FindAsync(IEnumerable<Uri> candidates)
    {
        foreach (var candidate in candidates)
        {
            if (await PanelAtAsync(candidate) is not { } panel) continue;
            if (panel.Scheme == "https") return panel;
            return await AskAsync(new Uri(panel, "/api/control-plane/panel")) is { } better && await PanelAtAsync(better) is { } found ? found : panel;
        }
        return null;
    }

    /// <summary>The panel that belongs to a control plane, if the control plane knows it.</summary>
    public async Task<Uri?> OfServerAsync(string controlPlaneUrl) =>
        PanelAddress.OriginOf(controlPlaneUrl) is { } server ? await AskAsync(new Uri(server, "/api/v1/panel")) : null;

    private async Task<Uri?> PanelAtAsync(Uri origin)
    {
        try
        {
            using var answer = await _http.GetAsync(new Uri(origin, "/manifest.webmanifest"));
            if (!answer.IsSuccessStatusCode) return null;
            using var manifest = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
            var name = manifest.RootElement.GetProperty("short_name").GetString();
            // An address may lead on to another, from http to https for example.
            return name == "UzakEkran" ? PanelAddress.OriginOf(answer.RequestMessage?.RequestUri?.AbsoluteUri) : null;
        }
        catch (Exception e) when (IsNoAnswer(e))
        {
            return null;
        }
    }

    private async Task<Uri?> AskAsync(Uri address)
    {
        try
        {
            using var answer = JsonDocument.Parse(await _http.GetStringAsync(address));
            return PanelAddress.OriginOf(answer.RootElement.GetProperty("url").GetString());
        }
        catch (Exception e) when (IsNoAnswer(e))
        {
            return null;
        }
    }

    private static bool IsNoAnswer(Exception e) =>
        e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException;

    /// <summary>What tells one version of the panel's page from the next; null if it cannot be read.</summary>
    public async Task<string?> VersionAsync(Uri origin)
    {
        try
        {
            using var answer = await _http.GetAsync(origin);
            return answer.IsSuccessStatusCode ? answer.Headers.ETag?.Tag : null;
        }
        catch (Exception e) when (IsNoAnswer(e))
        {
            return null;
        }
    }
}
