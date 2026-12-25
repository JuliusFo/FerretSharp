using System.Text.RegularExpressions;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Connections;

/// <summary>Failure with a user-facing message and, if available, the Oracle error code (<c>ORA-01017</c>).</summary>
public partial class DatabaseException(string message, string? errorCode = null, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>
    /// Errors after which the session is gone: killed, idle timeout (profile <c>IDLE_TIME</c>), network or instance
    /// failure. Only a new connection helps.
    /// </summary>
    private static readonly HashSet<string> ConnectionLostCodes =
    [
        "ORA-00028", "ORA-00603", "ORA-01012", "ORA-01089", "ORA-01092", "ORA-02396", "ORA-03113", "ORA-03114",
        "ORA-03135", "ORA-12537", "ORA-12547", "ORA-12570", "ORA-12571",
    ];

    public string? ErrorCode { get; } = errorCode;

    /// <summary>The statement that failed, if the error came from one (shown in the error dialog, binds masked on Prod).</summary>
    public QuerySpec? Statement { get; init; }

    /// <summary>The session is gone; reconnecting is the only remedy.</summary>
    public bool IsConnectionLost { get; init; } = IsConnectionLostCode(errorCode);

    /// <summary>
    /// False if the connection was closed before the call was sent: a commit then certainly did not arrive (deep review 3.84.0 write
    /// path, A23).
    /// </summary>
    public bool WasSent { get; init; } = true;

    /// <summary>
    /// For a lost connection: how long the session had been idle and the last break it sent (<c>OracleSession.Breaks</c>), for
    /// the log – to tell a connection the network dropped from one a cancelled command left out of step. Null otherwise.
    /// </summary>
    public string? SessionHistory { get; internal set; }

    public static bool IsConnectionLostCode(string? errorCode) => errorCode is not null && ConnectionLostCodes.Contains(errorCode);

    /// <summary>"ORA-00942: Tabelle … ist nicht vorhanden" or just the message.</summary>
    public string Display => ErrorCode is null ? Message : $"{ErrorCode}: {Message}";

    /// <summary>
    /// The error for log and SQL history: on Prod (<paramref name="codesOnly"/>) only the Oracle error codes – Oracle 23 puts
    /// column values into the text of plain DML errors (ORA-00001 with ORA-03301 "row with column values …", ORA-01722 with the
    /// string), PL/SQL whatever it raises (R11 A17, decision of the user). The error dialog stays complete (<see cref="Display"/>).
    /// A message of FerretSharp's own (no code) stays as it is.
    /// </summary>
    public string LogText(bool codesOnly) =>
        !codesOnly || ErrorCode is null
            ? Display
            : string.Join(", ", new[] { ErrorCode }.Concat(OracleCode().Matches(Message).Select(m => m.Value)).Distinct(StringComparer.Ordinal));

    /// <summary>The text names an Oracle error (<c>ORA-00001</c>, <c>PLS-00201</c>): it comes from the database.</summary>
    internal static bool HasOracleCode(string text) => OracleCode().IsMatch(text);

    /// <summary>Only the Oracle error codes of <paramref name="text"/>, in order, each once.</summary>
    internal static string CodesIn(string text) =>
        string.Join(", ", OracleCode().Matches(text).Select(m => m.Value).Distinct(StringComparer.Ordinal));

    [GeneratedRegex(@"\b(?:ORA|PLS)-\d{5}\b")]
    private static partial Regex OracleCode();
}

/// <summary>
/// FerretSharp refuses an operation for a reason the user should read (localized message): a locked workspace, an open
/// transaction, a row without key … Neither a database error nor a bug – the UI shows the message as it is. Derives from
/// <see cref="InvalidOperationException"/>, which these refusals were before (existing handlers keep working); plain
/// <see cref="InvalidOperationException"/>s stay for guards against programming mistakes.
/// </summary>
public class RefusedException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>
/// DDL not started (WP-22): another session holds locks on the table – it has written to it and not committed. ALTER TABLE
/// would wait for that transaction and could not be cancelled meanwhile (ADR 0019).
/// </summary>
public sealed class TableBusyException(string message) : RefusedException(message);

/// <summary>The workspace is not open (any more): closed or disconnected while a call for it was on its way.</summary>
public sealed class WorkspaceClosedException() : RefusedException(WorkspaceText.WorkspaceNotOpen);
