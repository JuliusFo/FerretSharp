using FerretSharp.Core.Connections;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>
/// Logs what a component's <see cref="ErrorBoundary"/> caught (code review R11). Blazor's own logger in the WebView writes the
/// whole <see cref="Exception.ToString"/> as the message – a database error with the values Oracle 23 puts into it, past every
/// redaction. Here the exception goes as exception, without database text (<see cref="LoggedErrors.ForLog"/>). The host
/// registers it in place of Blazor's.
/// </summary>
public sealed partial class ErrorBoundaryLog(ILogger<ErrorBoundary> logger) : IErrorBoundaryLogger
{
    public ValueTask LogErrorAsync(Exception exception)
    {
        Failed(logger, LoggedErrors.ForLog(exception));
        return ValueTask.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A component failed")]
    private static partial void Failed(ILogger logger, Exception exception);
}
