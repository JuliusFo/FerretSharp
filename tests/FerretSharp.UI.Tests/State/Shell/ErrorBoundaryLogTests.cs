using FerretSharp.Core.Connections;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Code review R11: what a component's error boundary catches goes into the log as exception, without the values Oracle 23
/// writes into a database error – Blazor's own logger wrote the whole text as message.
/// </summary>
public sealed class ErrorBoundaryLogTests
{
    [Fact]
    public async Task A_database_error_is_logged_with_its_codes_only()
    {
        var logger = new ExceptionLogger();
        var error = new DatabaseException("ORA-01722: invalid number: 'Müller'", "ORA-01722");

        await new ErrorBoundaryLog(logger).LogErrorAsync(error);

        var (message, exception) = Assert.Single(logger.Entries);
        Assert.DoesNotContain("Müller", message);
        Assert.NotNull(exception);
        Assert.DoesNotContain("Müller", exception.ToString());
        Assert.Contains("ORA-01722", exception.ToString());
    }

    private sealed class ExceptionLogger : ILogger<ErrorBoundary>
    {
        public List<(string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((formatter(state, exception), exception));
    }
}
