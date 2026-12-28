using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core;
using Xunit;

namespace UzakEkran.Agent.Tests;

/// <summary>A log that cannot be written must not end the agent.</summary>
public sealed class SafeLoggerProviderTests
{
    private sealed class Provider(Action<string> write) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            write(formatter(state, exception));
        public void Dispose() { }
    }

    [Fact]
    public void AFailingLogIsToldOnceAndTheOthersStillWrite()
    {
        var written = new List<string>();
        var failures = new List<Exception>();
        using var factory = LoggerFactory.Create(b =>
        {
            b.AddProvider(new SafeLoggerProvider(new Provider(_ => throw new InvalidOperationException("Cannot open log")), failures.Add));
            b.AddProvider(new Provider(written.Add));
        });
        var log = factory.CreateLogger("test");

        log.LogWarning("bir");
        log.LogWarning("iki");

        Assert.Equal(["bir", "iki"], written);
        Assert.Equal("Cannot open log", Assert.Single(failures).Message);
    }

    [Fact]
    public void AWorkingLogGetsWhatItsFilterLetsThrough()
    {
        var written = new List<string>();
        using var factory = LoggerFactory.Create(b => b
            .SetMinimumLevel(LogLevel.Trace)
            .AddFilter<SafeLoggerProvider>(null, LogLevel.Warning)
            .AddProvider(new SafeLoggerProvider(new Provider(written.Add), ex => throw ex)));

        factory.CreateLogger("test").LogInformation("bir");
        factory.CreateLogger("test").LogWarning("iki");

        Assert.Equal(["iki"], written);
    }
}
