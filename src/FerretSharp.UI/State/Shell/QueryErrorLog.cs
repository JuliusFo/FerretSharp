using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

public static partial class QueryErrorLog
{
    /// <summary>
    /// Logs a failed query with its statement; passwords in the text are masked, and on Prod connections the bind values and
    /// the string literals of the text too (review 3.40.0, SE-6) – and of the error only its Oracle codes: Oracle 23 puts
    /// column values into the message (R11 A17).
    /// </summary>
    /// <param name="mask">Masked whatever the connection is: the statement carries values of one that is (a copy out of Prod).</param>
    public static void Log(ILogger logger, DatabaseException error, ConnectionProfile? profile, bool mask = false)
    {
        var masks = mask || profile?.MasksValues == true;
        // The text first: the masked binds follow it as comments, which would go with the statement's own.
        var statement = error.Statement is { } s
            ? BindValues.Describe(s with { Sql = masks ? SqlRedaction.WithoutLiterals(SqlRedaction.Redact(s.Sql)) : SqlRedaction.Redact(s.Sql) }, masks)
            : "(no statement)";
        if (error.SessionHistory is { } history)
        {
            Lost(logger, error.LogText(masks), history, statement);
        }
        else
        {
            Failed(logger, error.LogText(masks), error.IsConnectionLost, statement);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Query failed: {Error} (connection lost: {Lost})\n{Statement}")]
    private static partial void Failed(ILogger logger, string error, bool lost, string statement);

    /// <summary>A lost connection with what its session did before (idle time, the last break sent): network or driver.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Query failed: {Error} (connection lost: True; {History})\n{Statement}")]
    private static partial void Lost(ILogger logger, string error, string history, string statement);
}
