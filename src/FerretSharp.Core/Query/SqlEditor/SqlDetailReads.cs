using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>
/// The table structures one hover or one request for enum hints (WP-108) reads, all within <see cref="SqlSchemaHover.ReadLimit"/>
/// together – not each (review WP-108, 3: five unloaded tables over a silent VPN made 15 s). A read that is not done in
/// time goes on in the cache and is there for the next request; every read is awaited, so a late failure is observed.
/// </summary>
internal sealed class SqlDetailReads : IDisposable
{
    private readonly SchemaCache _schema;
    private readonly bool _automatic;
    private readonly CancellationToken _caller;
    private readonly CancellationTokenSource _timeout;
    private readonly CancellationTokenSource _deadline;

    /// <param name="automatic">
    /// Asked by the editor itself (the enum hints after every pause and scroll): a table whose last read failed is not read
    /// again until a read succeeds or the schema is reloaded (review WP-108, 4). The hover asks because of the user and reads.
    /// </param>
    public SqlDetailReads(SqlSchemaContext context, bool automatic, CancellationToken cancellationToken)
    {
        _schema = context.Schema;
        _automatic = automatic;
        _caller = cancellationToken;
        _timeout = new CancellationTokenSource(SqlSchemaHover.ReadLimit, context.Time ?? TimeProvider.System);
        _deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _timeout.Token);
    }

    /// <summary>The structure of <paramref name="table"/>; null if it cannot be read, or not in the time left.</summary>
    public async Task<TableDetails?> GetAsync(TableSummary table)
    {
        if (_schema.TryGetLoadedDetails(table.Ref) is { } loaded)
        {
            return loaded;
        }

        if (_deadline.IsCancellationRequested || (_automatic && _schema.DetailsFailed(table.Ref)))
        {
            _caller.ThrowIfCancellationRequested();
            return null;
        }

        try
        {
            return await _schema.GetDetailsAsync(table, _deadline.Token);
        }
        catch (OperationCanceledException) when (!_caller.IsCancellationRequested)
        {
            return null; // the time is up: the read goes on in the cache
        }
        catch (DatabaseException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _deadline.Dispose();
        _timeout.Dispose();
    }
}
