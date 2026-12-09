using System.Text;

namespace FerretSharp.Core.Connections;

/// <summary>
/// Exceptions for the log without what the database wrote into them (code review R11): Oracle 23 puts column values into the
/// message of plain DML errors, PL/SQL whatever it raises (R11 A17). A place that logs an exception without knowing its
/// connection – the app's log sink, a component's error boundary – cannot ask <see cref="ConnectionProfile.MasksValues"/>, so
/// it keeps only the Oracle error codes of such a message, on every connection. A failed statement with its connection goes
/// through <c>QueryErrorLog</c> instead, which masks on Prod only.
/// </summary>
public static class LoggedErrors
{
    /// <summary>
    /// <paramref name="exception"/> itself if no message in its chain comes from the database; otherwise a stand-in whose
    /// text (<see cref="Exception.ToString"/>, what the log writes) has the types and stack traces of the whole chain and, for
    /// a message from the database, only its error codes. A stand-in comes back as it is.
    /// </summary>
    public static Exception ForLog(Exception exception) =>
        exception is not RedactedException && Chain(exception).Any(FromDatabase) ? new RedactedException(exception) : exception;

    /// <summary>A database error with its code (the message may hold values), or any message naming an Oracle error.</summary>
    private static bool FromDatabase(Exception exception) =>
        exception is DatabaseException { ErrorCode: not null } || DatabaseException.HasOracleCode(exception.Message);

    private static string MessageOf(Exception exception) => exception switch
    {
        DatabaseException { ErrorCode: not null } database => database.LogText(codesOnly: true),
        _ when DatabaseException.HasOracleCode(exception.Message) => DatabaseException.CodesIn(exception.Message),
        _ => exception.Message,
    };

    private static IEnumerable<Exception> Chain(Exception exception)
    {
        yield return exception;
        IEnumerable<Exception> inner = exception is AggregateException aggregate ? aggregate.InnerExceptions : exception.InnerException is { } one ? [one] : [];
        foreach (var next in inner.SelectMany(Chain))
        {
            yield return next;
        }
    }

    /// <summary>Like <see cref="Exception.ToString"/>: type, message, inner exceptions, stack trace.</summary>
    private static void Append(StringBuilder text, Exception exception)
    {
        text.Append(exception.GetType().FullName).Append(": ").Append(MessageOf(exception));
        if (exception is AggregateException aggregate)
        {
            for (var i = 0; i < aggregate.InnerExceptions.Count; i++)
            {
                text.AppendLine().Append(" ---> (Inner Exception #").Append(i).Append(") ");
                Append(text, aggregate.InnerExceptions[i]);
                text.Append("<---");
            }
        }
        else if (exception.InnerException is { } inner)
        {
            text.Append(" ---> ");
            Append(text, inner);
            text.AppendLine().Append("   --- End of inner exception stack trace ---");
        }

        if (exception.StackTrace is { } stack)
        {
            text.AppendLine().Append(stack);
        }
    }

    /// <summary>Never thrown: stands in for the logged exception, its text is the redacted chain.</summary>
    private sealed class RedactedException(Exception original) : Exception(MessageOf(original))
    {
        private readonly string _text = Text(original);

        public override string ToString() => _text;

        private static string Text(Exception original)
        {
            var text = new StringBuilder();
            Append(text, original);
            return text.ToString();
        }
    }
}
