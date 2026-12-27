namespace UzakEkran.Agent.Desktop;

/// <summary>A notification that the page shows. <paramref name="Clicked"/> tells the page that it was opened.</summary>
internal sealed record PanelNotification(string Title, string Body, Action Clicked);

/// <summary>The browser part of the window. Everything happens on the window's thread.</summary>
internal interface IPanelView : IDisposable
{
    Control Control { get; }

    /// <summary>A message of the panel's page, as JSON.</summary>
    event Action<string>? Message;
    event Action<PanelNotification>? Notified;
    /// <summary>The page starts over; what it said before no longer holds.</summary>
    event Action? Leaving;
    event Action? Loaded;
    /// <summary>The page could not be loaded; with the reason, for people.</summary>
    event Action<string>? Failed;
    /// <summary>The browser is gone, or a newer one waits: another view has to take over.</summary>
    event Action<ViewEnd>? Ended;
    event Action<bool>? FullScreenChanged;

    /// <summary>Starts the browser and opens the panel.</summary>
    Task OpenAsync(Uri panel);
    void Reload();
    /// <summary>Sends JSON to the page.</summary>
    void Post(string json);
}

internal enum ViewEnd
{
    Crashed,
    /// <summary>Windows has updated the browser; this view goes on with the old one.</summary>
    Outdated,
}

/// <summary>Windows has no WebView2 runtime.</summary>
internal sealed class BrowserMissingException(Exception inner) : Exception("WebView2 runtime not found", inner);
