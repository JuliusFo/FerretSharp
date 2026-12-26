using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>
/// The indexes of a tab's table, for the columns the code filters by without one (WP-40): read once per reload of the tab
/// (F5, after DDL) and only when a view that marks them asks and the code filters by a column of the table – three queries,
/// over the VPN not for nothing. One per tab: the "Usage" and the "Columns" view share the read.
/// </summary>
/// <remarks>Used on the UI thread only.</remarks>
public sealed class CodeUsageIndexes(ShellState shell, ILogger logger, ActiveConnection active) : IDisposable
{
    private readonly CancellationTokenSource _closed = new();
    private bool _disposed;
    private Task _reading = Task.CompletedTask;

    /// <summary>The version of the tab the indexes were (or are being) read for.</summary>
    private int? _version;

    /// <summary>
    /// Null until read, for a view (it has none) and after a read that failed: no marks then, also not those of the read
    /// before – they may be from before the DDL.
    /// </summary>
    public IReadOnlyList<IndexInfo>? Indexes { get; private set; }

    /// <summary>Reading failed: a note says why, a reload reads again.</summary>
    public DatabaseException? Error { get; private set; }

    /// <summary>Reads the indexes if they are needed and not there yet, or waits for the read another view began.</summary>
    /// <param name="version">Counted up by the tab to reload.</param>
    /// <returns>Whether there was something to wait for: the view renders again.</returns>
    public async Task<bool> EnsureAsync(int version, TableDetails details, ClrModelMapping? mapping, CodeUsageResult? usage)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (_disposed)
        {
            return false;
        }

        if (_version != version)
        {
            if (details.Table.Kind == TableKind.View || mapping is null || usage is null || active.Schema is not { } schema
                || !CodeUsageRows.Columns(mapping, usage.Index, details).Any(r => r.Filtered))
            {
                return false;
            }

            _version = version;
            _reading = ReadAsync(version, details.Table.Ref, schema);
        }
        else if (_reading.IsCompleted)
        {
            return false;
        }

        await _reading;
        return !_disposed;
    }

    private async Task ReadAsync(int version, TableRef table, SchemaCache schema)
    {
        var token = _closed.Token;
        var result = await shell.RunDbAsync(logger, active, () => schema.GetIndexesAsync(table, token), token);
        if (result.Cancelled || _version != version)
        {
            return;
        }

        Indexes = result.Succeeded ? result.Value : null;
        Error = result.Error;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            CancelOffThread.End(_closed);
        }
    }
}
