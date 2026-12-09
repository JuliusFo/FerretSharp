using FerretSharp.Core.Connections;
using Serilog.Core;
using Serilog.Events;

namespace FerretSharp.App.Services;

/// <summary>
/// In front of the log file: every logged exception goes through <see cref="LoggedErrors.ForLog"/> (code review R11), so a
/// database error that reaches a catch-all (the shell, the UI thread's handler, an unobserved task) keeps only its Oracle
/// codes – whoever logs it does not know the connection. Owns the file sink and disposes it.
/// </summary>
internal sealed class RedactingLogSink(Logger file) : ILogEventSink, IDisposable
{
    public void Emit(LogEvent logEvent)
    {
        if (logEvent.Exception is { } exception && LoggedErrors.ForLog(exception) is var logged && !ReferenceEquals(logged, exception))
        {
            logEvent = new LogEvent(
                logEvent.Timestamp, logEvent.Level, logged, logEvent.MessageTemplate,
                logEvent.Properties.Select(p => new LogEventProperty(p.Key, p.Value)),
                logEvent.TraceId ?? default, logEvent.SpanId ?? default);
        }

        file.Write(logEvent);
    }

    public void Dispose() => file.Dispose();
}
