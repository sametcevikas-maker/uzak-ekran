using Microsoft.Extensions.Logging;

namespace UzakEkran.Agent.Core;

/// <summary>
/// Passes log entries on to another provider and keeps its failures to itself. Windows can refuse
/// to open the event log ("Access is denied"), and without this the exception comes out of the
/// LogWarning call: it ended the agent while it was starting. The other providers still get the entry.
/// </summary>
/// <param name="inner">The provider that may fail.</param>
/// <param name="failed">Told about the first failure only.</param>
public sealed class SafeLoggerProvider(ILoggerProvider inner, Action<Exception> failed) : ILoggerProvider, ISupportExternalScope
{
    private int _told;

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new SafeLogger(inner.CreateLogger(categoryName), this);

    /// <inheritdoc />
    public void SetScopeProvider(IExternalScopeProvider scopeProvider) =>
        (inner as ISupportExternalScope)?.SetScopeProvider(scopeProvider);

    /// <inheritdoc />
    public void Dispose() => inner.Dispose();

    private void Failed(Exception ex)
    {
        if (Interlocked.Exchange(ref _told, 1) == 0)
        {
            failed(ex);
        }
    }

    private sealed class SafeLogger(ILogger inner, SafeLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            try
            {
                inner.Log(logLevel, eventId, state, exception, formatter);
            }
            catch (Exception ex)
            {
                provider.Failed(ex);
            }
        }
    }
}
