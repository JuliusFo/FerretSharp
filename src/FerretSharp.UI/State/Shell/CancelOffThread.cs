namespace FerretSharp.UI.State;

/// <summary>
/// Cancels work that may sit in ODP.NET on a pool thread: <c>OracleCommand.Cancel()</c> sends the break synchronously, and
/// over a silent VPN it blocks (review 3.40.0, A3). The source stays with its owner, who frees it once the work ended – freed
/// here, a cancel still on its way found it gone and the work went on (review 3.54.0, A3, B10).
/// </summary>
public static class CancelOffThread
{
    public static void Run(CancellationTokenSource? source) => Run(source, free: false);

    /// <summary>
    /// For a view that goes: cancels and then frees a source nobody else frees. Waited for (<c>CancelAsync</c>), the views of a page
    /// loaded anew went one after the other, each held by the break – and no shell answered meanwhile (review 3.83.0 windows, A9).
    /// </summary>
    public static void End(CancellationTokenSource source) => Run(source, free: true);

    private static void Run(CancellationTokenSource? source, bool free)
    {
        if (source is null)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                source.Cancel();
                if (free)
                {
                    source.Dispose();
                }
            }
            catch (ObjectDisposedException)
            {
                // the work ended meanwhile, and freed its source
            }
        });
    }
}
