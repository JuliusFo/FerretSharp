namespace FerretSharp.Core.IO;

/// <summary>
/// One access to a store's file at a time, in the order of the calls and off the caller's thread. The whole of it – waiting, reading,
/// writing – needs nothing of the caller's thread: of two settings changed right before quitting, the second waited for the UI thread
/// that the exit blocks, and was lost (review 3.84.0 saved-state, code review 4).
/// </summary>
internal sealed class FileGate
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Runs <paramref name="read"/> when its turn comes.</summary>
    public Task<T> ReadAsync<T>(Func<Task<T>> read, CancellationToken cancellationToken)
    {
        var turn = _gate.WaitAsync(cancellationToken); // here, on the caller's thread: the order of the calls
        return Task.Run(() => InTurnAsync(turn, read), CancellationToken.None);
    }

    /// <summary>As <see cref="ReadAsync{T}"/>, and the exit of the app waits for it (<see cref="AtomicJsonFile.WhenWrittenAsync"/>).</summary>
    public Task<T> SaveAsync<T>(Func<Task<T>> save, CancellationToken cancellationToken)
    {
        var turn = _gate.WaitAsync(cancellationToken);
        return AtomicJsonFile.OnPool(() => InTurnAsync(turn, save));
    }

    /// <inheritdoc cref="SaveAsync{T}"/>
    public Task SaveAsync(Func<Task> save, CancellationToken cancellationToken) =>
        SaveAsync(async () =>
        {
            await save();
            return true;
        }, cancellationToken);

    private async Task<T> InTurnAsync<T>(Task turn, Func<Task<T>> work)
    {
        await turn;
        try
        {
            return await work();
        }
        finally
        {
            _gate.Release();
        }
    }
}
