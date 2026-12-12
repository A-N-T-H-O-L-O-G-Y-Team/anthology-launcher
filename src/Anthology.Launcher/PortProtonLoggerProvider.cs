using Microsoft.Extensions.Logging;

namespace Anthology.Launcher;

// Blazor can catch a component error itself before WPF's exception handler sees it.
// Capture those failures in the same player-supplied log, not general HTTP traffic.
internal sealed class PortProtonLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new ComponentLogger(categoryName);
    public void Dispose() { }

    private sealed class ComponentLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Error
            && category.StartsWith("Microsoft.AspNetCore.Components", StringComparison.Ordinal);
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level))
                PortProtonDiagnostics.Log(category + ": " + formatter(state, exception) + "\n" + exception);
        }
    }
}
