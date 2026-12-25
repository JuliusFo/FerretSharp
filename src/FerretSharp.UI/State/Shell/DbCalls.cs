using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>What came of a database call from the UI (<see cref="DbCalls.RunDbAsync{T}"/>).</summary>
/// <param name="Value">The result; default unless <see cref="Succeeded"/>.</param>
/// <param name="Error">
/// What went wrong, to show (<see cref="DatabaseException.Display"/>, "Details" with the statement): a database error, or a
/// refusal (<see cref="RefusedException"/>) as one without error code.
/// </param>
/// <param name="Cancelled">Cancelled, or the workspace was closed meanwhile – nobody waits for the result; show nothing.</param>
public readonly record struct DbResult<T>(T? Value, DatabaseException? Error, bool Cancelled)
{
    public bool Succeeded => Error is null && !Cancelled;

    /// <summary>FerretSharp refused (invalid filter, locked workspace …): no statement ran, there are no details to show.</summary>
    public bool IsRefusal => Error?.InnerException is RefusedException;

    /// <summary>The call went to a connection that masks values (Prod): the error dialog hides the binds of <see cref="Error"/>.</summary>
    public bool MaskValues { get; init; }

    /// <summary>The connection the call went to, for a notice about it (WP-110); null if none was given.</summary>
    public NoticeSource? Source { get; init; }
}

/// <summary>
/// The one way components call the database (R2): off the UI thread, and every failure handled the same – a database
/// error is logged with its statement (binds masked on Prod) and reported, so a lost connection shows the banner; a
/// refusal comes back as error without being logged; cancellation and a closed workspace are silent. Anything else is a
/// bug and goes on to the tab's error boundary.
/// </summary>
public static class DbCalls
{
    /// <param name="logger">The component's logger (the log names where it failed).</param>
    /// <param name="connection">
    /// The connection the call goes to (the cascaded one): bind values of Prod connections are not logged, and a lost session
    /// is reported to it, so its banner shows – also for a connection in the background (WP-24).
    /// </param>
    /// <param name="mask">
    /// Values stay out of log and dialog also where the connection does not mask them: rows of Prod checked against or written into
    /// another connection (deep review 3.83.0 copy-export-restore, A14).
    /// </param>
    public static Task<DbResult<T>> RunDbAsync<T>(
        this ShellState shell, ILogger logger, ActiveConnection? connection, Func<Task<T>> call, CancellationToken cancellationToken = default, bool mask = false) =>
        shell.CallDbAsync(logger, connection, () => Task.Run(call, cancellationToken), mask);

    /// <summary>
    /// Like <see cref="RunDbAsync{T}"/>, but on the caller's thread: for a sequence that changes UI state between its database
    /// calls (writing, commit – <see cref="WorkspaceEditing"/>). The database calls themselves are asynchronous.
    /// </summary>
    public static async Task<DbResult<T>> CallDbAsync<T>(this ShellState shell, ILogger logger, ActiveConnection? connection, Func<Task<T>> call, bool mask = false)
    {
        try
        {
            return new DbResult<T>(await call(), null, false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WorkspaceClosedException)
        {
            return new DbResult<T>(default, null, true);
        }
        catch (DatabaseException ex)
        {
            QueryErrorLog.Log(logger, ex, connection?.Profile, mask);
            if (connection?.ReportLost(ex) == true)
            {
                shell.NotifyChanged();
            }

            return new DbResult<T>(default, ex, false) { MaskValues = mask || connection?.Profile?.MasksValues == true, Source = NoticeSource.Of(connection) };
        }
        catch (RefusedException ex)
        {
            return new DbResult<T>(default, new DatabaseException(ex.Message, inner: ex), false)
            {
                MaskValues = mask || connection?.Profile?.MasksValues == true, Source = NoticeSource.Of(connection),
            };
        }
    }

    /// <summary>
    /// For actions without a place of their own to show errors (status bar, menus): a database error opens the error dialog,
    /// a refusal becomes a notice. True if the call succeeded.
    /// </summary>
    /// <param name="inBackground">
    /// It ran on while the user did something else (an export, copying whole columns): a refusal counts as unread then.
    /// </param>
    public static bool ShowFailure<T>(this ShellState shell, DbResult<T> result, bool inBackground = false)
    {
        if (result.Error is { } error)
        {
            if (result.IsRefusal)
            {
                // A refused filter names its value; the notice history leaves it out on Prod (WP-110).
                // A refusal around a database error (a copy that failed at a step) is a failure, not an answer to the click.
                var level = error.InnerException?.InnerException is DatabaseException { ErrorCode: not null } ? NoticeLevel.Error
                    : inBackground ? NoticeLevel.Warning
                    : NoticeLevel.Info;
                shell.Notify(error.Message, level: level, on: result.Source, error: error,
                    masked: error.InnerException is QueryValidationException ? ShellText.Notices_ValueRefused : null, maskValues: result.MaskValues);
            }
            else
            {
                shell.ShowFailed(error, result.MaskValues, result.Source);
            }
        }

        return result.Succeeded;
    }

    /// <inheritdoc cref="RunDbAsync{T}"/>
    public static Task<DbResult<bool>> RunDbAsync(
        this ShellState shell, ILogger logger, ActiveConnection? connection, Func<Task> call, CancellationToken cancellationToken = default, bool mask = false) =>
        shell.RunDbAsync(logger, connection, async () =>
        {
            await call();
            return true;
        }, cancellationToken, mask);
}
