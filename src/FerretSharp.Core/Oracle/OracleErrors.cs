using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Core.Oracle;

/// <summary>
/// A statement failed; carries it for the error dialog. <see cref="Exception.InnerException"/> is the
/// <see cref="OracleException"/>, or null if the connection was already closed. Never leaves <see cref="OracleSession"/>:
/// its public methods translate it (<see cref="OracleErrors.Translate"/>).
/// </summary>
internal sealed class OracleStatementException(string sql, IReadOnlyList<QueryParameter> parameters, OracleException? inner)
    : Exception(inner?.Message ?? OracleText.ConnectionLost, inner)
{
    public QuerySpec Statement { get; } = new(sql, parameters);

    public OracleException? Oracle { get; } = inner;

    /// <summary><see cref="DatabaseException.WasSent"/>.</summary>
    public bool WasSent { get; init; } = true;
}

/// <summary>The Oracle errors FerretSharp reacts to – one place instead of numbers spread over the code.</summary>
internal static class OracleErrorCodes
{
    /// <summary>ORA-01013: user requested cancel of current operation.</summary>
    public const int UserCancelled = 1013;

    /// <summary>ORA-02091: transaction rolled back (a deferred constraint failed at commit).</summary>
    public const int TransactionRolledBack = 2091;

    /// <summary>ORA-00054: resource busy – DDL on an object another session holds locks on (DDL does not wait by default).</summary>
    public const int ResourceBusy = 54;

    /// <summary>
    /// ORA-24344: success with compilation error – CREATE of PL/SQL (a trigger, WP-26) ran, the object exists but is invalid;
    /// its errors are in <c>ALL_ERRORS</c>. SQL*Plus shows it as a warning, ODP.NET throws.
    /// </summary>
    public const int CompiledWithErrors = 24344;
    /// <summary>
    /// ORA-24381: error(s) in array DML – an array-bound statement (WP-42) failed for some rows; the errors of the rows
    /// (ORA-02291 …) come along in <see cref="OracleException.Errors"/>.
    /// </summary>
    public const int ArrayDmlErrors = 24381;

    /// <summary>ORA-01555: the undo no longer holds what the snapshot needs.</summary>
    public const int SnapshotTooOld = 1555;

    /// <summary>ORA-01466: table definition changed since the snapshot (also within about a second after DDL).</summary>
    public const int DefinitionChanged = 1466;

    /// <summary>
    /// A read-only snapshot that cannot serve the query, fixed by a new one: snapshot too old (ORA-01555), table definition
    /// changed (ORA-01466), segment created since the snapshot (ORA-08176, first row of a table with deferred segments).
    /// </summary>
    public static readonly IReadOnlySet<int> SnapshotUnusable = new HashSet<int> { SnapshotTooOld, DefinitionChanged, 8176 };

    /// <summary>Row locked by another session: WAIT timeout (ORA-30006; Oracle 23 reports ORA-00054 instead) or NOWAIT.</summary>
    public static readonly IReadOnlySet<int> RowLocked = new HashSet<int> { 30006, ResourceBusy };

    /// <summary>ORA-01031: insufficient privileges.</summary>
    public const int InsufficientPrivileges = 1031;

    /// <summary>
    /// ORA-41900: missing … privilege on "…" – Oracle 23 since 23.26 names the privilege a SELECT, a write or <c>AS OF</c> on another owner's table
    /// lacks (measured; GRANT and DDL without the right still get ORA-01031, a table the user may not read at all ORA-00942).
    /// </summary>
    public const int MissingObjectPrivilege = 41900;

    /// <summary>No rights on a dictionary view (V$…): table or view does not exist (ORA-00942), insufficient privileges (ORA-01031).</summary>
    public static readonly IReadOnlySet<int> MissingRights = new HashSet<int> { 942, InsufficientPrivileges };

    /// <summary>"ORA-00942".</summary>
    public static string Code(int number) => $"ORA-{number:00000}";

    /// <summary>
    /// The error is a cancel: ORA-01013 on top, or further down the stack when the cancel hit recursive SQL – then Oracle reports
    /// what the recursive call failed with first (CI, 2026-11-07: ORA-22303 type "XDB"."XDB$STRING_LIST_T" not found, ORA-00604,
    /// ORA-01013 for a cancelled <c>COUNT(*)</c> over <c>all_objects</c>).
    /// Only when the caller cancelled: the message is the server's text, and a PL/SQL error passing on another error's text can
    /// carry ORA-01013 too – without a cancel of its own that is an error, not a cancel.
    /// </summary>
    public static bool IsCancel(int number, string? message) =>
        number == UserCancelled || (message?.Contains(Code(UserCancelled), StringComparison.Ordinal) ?? false);

    /// <summary>The error is one of <paramref name="numbers"/>.</summary>
    public static bool IsAny(this DatabaseException error, IReadOnlySet<int> numbers) =>
        error.ErrorCode is { } code && numbers.Any(n => Code(n) == code);
}

internal static class OracleErrors
{
    /// <summary>Maps driver/configuration failures to <see cref="DatabaseException"/>; null for anything else.</summary>
    public static DatabaseException? Translate(Exception ex) => ex switch
    {
        OracleStatementException { Oracle: { } oracle } statement when FirstRowError(oracle) is { } row => new DatabaseException(
            OracleConnectionTester.CleanMessage(row.Message), OracleErrorCodes.Code(row.Number), oracle) { Statement = statement.Statement },
        OracleStatementException { Oracle: { } oracle } statement => new DatabaseException(
            OracleConnectionTester.CleanMessage(oracle.Message), OracleErrorCodes.Code(oracle.Number), oracle) { Statement = statement.Statement },
        OracleStatementException closed => new DatabaseException(closed.Message, inner: closed)
        {
            Statement = closed.Statement,
            IsConnectionLost = true,
            WasSent = closed.WasSent,
        },
        OracleException oracle => new DatabaseException(
            OracleConnectionTester.CleanMessage(oracle.Message), OracleErrorCodes.Code(oracle.Number), oracle),
        ConnectionConfigurationException config => new DatabaseException(config.Message, inner: config),
        _ => null,
    };

    /// <summary>
    /// For ORA-24381 (array DML), the first row's own error – the constraint, the value too large – instead of the summary,
    /// so the message says what went wrong and the error code maps like a single statement's; null for any other error.
    /// </summary>
    private static OracleError? FirstRowError(OracleException oracle) =>
        oracle.Number == OracleErrorCodes.ArrayDmlErrors
            ? oracle.Errors.Cast<OracleError>().FirstOrDefault(e => e.Number is not (0 or OracleErrorCodes.ArrayDmlErrors))
            : null;
}
