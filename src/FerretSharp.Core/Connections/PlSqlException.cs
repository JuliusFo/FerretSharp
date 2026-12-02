namespace FerretSharp.Core.Connections;

/// <summary>
/// A PL/SQL block or CALL of the SQL editor failed (WP-94, ADR 0053): Oracle's error, and what the block wrote to
/// <c>DBMS_OUTPUT</c> before it – often what tells why. Its own work is gone (statement-level rollback, then the savepoint
/// before it); <see cref="TransactionEnded"/> says whether it ended the workspace's transaction before failing.
/// </summary>
public sealed class PlSqlException : DatabaseException
{
    public PlSqlException(DatabaseException error, IReadOnlyList<string?> output, bool outputCut, bool transactionEnded)
        : base(error.Message, error.ErrorCode, error.InnerException ?? error)
    {
        Statement = error.Statement;
        IsConnectionLost = error.IsConnectionLost;
        Output = output;
        OutputCut = outputCut;
        TransactionEnded = transactionEnded;
    }

    /// <summary>The lines of <c>DBMS_OUTPUT</c> up to the error; a null line is an empty <c>PUT_LINE</c>.</summary>
    public IReadOnlyList<string?> Output { get; }

    /// <summary>More output than is read (<see cref="Data.PlSqlRun.MaxOutputLines"/>, <see cref="Data.PlSqlRun.MaxOutputChars"/>): the rest was dropped.</summary>
    public bool OutputCut { get; }

    /// <summary>
    /// The block ended the workspace's transaction before it failed (dynamic SQL past the text check): what was written
    /// before is committed or rolled back, and nothing can be undone any more.
    /// </summary>
    public bool TransactionEnded { get; }
}
