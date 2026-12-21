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

    /// <summary>
    /// A text shown with the message of <paramref name="error"/> in it, without what the database wrote: each copy of a
    /// database error's message – with or without its code in front – becomes that error's codes; the rest of the text stays
    /// (the notice history on Prod, WP-110).
    /// </summary>
    public static string WithoutValues(string text, Exception error)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(error);
        foreach (var part in DatabaseErrors(error))
        {
            var codes = part.LogText(codesOnly: true);
            text = text.Replace(part.Display, codes, StringComparison.Ordinal).Replace(part.Message, codes, StringComparison.Ordinal);
        }

        foreach (var message in Chain(error).Select(e => e.Message).Where(DatabaseException.HasOracleCode))
        {
            text = text.Replace(message, DatabaseException.CodesIn(message), StringComparison.Ordinal);
        }

        return text;
    }

    /// <summary>A database error with its code (the message may hold values), or any message naming an Oracle error.</summary>
    private static bool FromDatabase(Exception exception) =>
        exception is DatabaseException { ErrorCode: not null } || DatabaseException.HasOracleCode(exception.Message);

    /// <summary>
    /// The message for the log. A database error keeps its codes; any other message has each copy of a database error's
    /// message from its chain replaced by that error's codes – <c>OracleErrors.Translate</c> takes the leading code off, so a
    /// wrapper or an <see cref="AggregateException"/> repeating it shows no code of its own (review of the fix). A message
    /// that still names an Oracle error after that keeps only its codes.
    /// </summary>
    private static string MessageOf(Exception exception, IReadOnlyList<DatabaseException> database)
    {
        if (exception is DatabaseException { ErrorCode: not null } own)
        {
            return own.LogText(codesOnly: true);
        }

        var text = exception.Message;
        var codes = new List<string>();
        foreach (var error in database)
        {
            if (text.Contains(error.Message, StringComparison.Ordinal))
            {
                text = text.Replace(error.Message, Marker(codes.Count), StringComparison.Ordinal);
                codes.Add(error.LogText(codesOnly: true));
            }
        }

        var namesOracleError = DatabaseException.HasOracleCode(text);
        for (var i = 0; i < codes.Count; i++)
        {
            text = text.Replace(Marker(i), codes[i], StringComparison.Ordinal);
        }

        return namesOracleError ? DatabaseException.CodesIn(text) : text;
    }

    /// <summary>Holds the place of a replaced message while the rest is checked for codes of its own (private use characters).</summary>
    private static string Marker(int index) => $"\uE000{index}\uE001";

    /// <summary>The database errors of the chain, longest message first, so a shorter one never cuts into a longer copy.</summary>
    private static List<DatabaseException> DatabaseErrors(Exception exception) =>
        Chain(exception).OfType<DatabaseException>()
            .Where(e => e is { ErrorCode: not null, Message.Length: > 0 })
            .DistinctBy(e => e.Message, StringComparer.Ordinal)
            .OrderByDescending(e => e.Message.Length)
            .ToList();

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
    private static void Append(StringBuilder text, Exception exception, IReadOnlyList<DatabaseException> database)
    {
        text.Append(exception.GetType().FullName).Append(": ").Append(MessageOf(exception, database));
        if (exception is AggregateException aggregate)
        {
            for (var i = 0; i < aggregate.InnerExceptions.Count; i++)
            {
                text.AppendLine().Append(" ---> (Inner Exception #").Append(i).Append(") ");
                Append(text, aggregate.InnerExceptions[i], database);
                text.Append("<---");
            }
        }
        else if (exception.InnerException is { } inner)
        {
            text.Append(" ---> ");
            Append(text, inner, database);
            text.AppendLine().Append("   --- End of inner exception stack trace ---");
        }

        if (exception.StackTrace is { } stack)
        {
            text.AppendLine().Append(stack);
        }
    }

    /// <summary>Never thrown: stands in for the logged exception, its text is the redacted chain.</summary>
    private sealed class RedactedException : Exception
    {
        private readonly string _text;

        public RedactedException(Exception original)
            : this(original, DatabaseErrors(original))
        {
        }

        private RedactedException(Exception original, IReadOnlyList<DatabaseException> database)
            : base(MessageOf(original, database))
        {
            var text = new StringBuilder();
            Append(text, original, database);
            _text = text.ToString();
        }

        public override string ToString() => _text;
    }
}
