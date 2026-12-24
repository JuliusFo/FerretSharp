using FerretSharp.Core.Connections;
using FerretSharp.Core.Display;

namespace FerretSharp.Core.Data;

/// <summary>What an export wrote.</summary>
/// <param name="Warnings">Values that could not be exported completely (LOBs only loaded as preview, texts shortened …).</param>
public sealed record ExportSummary(long Rows, IReadOnlyList<string> Warnings)
{
    /// <summary>Lookups of names that failed (their warnings are among <see cref="Warnings"/>): for the log.</summary>
    public IReadOnlyList<DatabaseException> Failures { get; init; } = [];
}

/// <summary>
/// Writes an export file block by block (WP-54): CSV (<see cref="DelimitedExport.CreateWriter"/>) or Excel
/// (<see cref="XlsxExport.CreateWriterAsync"/>). Nothing is complete before <see cref="FinishAsync"/>.
/// </summary>
public interface IExportWriter : IAsyncDisposable
{
    /// <summary>Rows written so far.</summary>
    long Rows { get; }

    /// <summary>Writes rows; false if the file is full (an Excel sheet) – the rest is left out, with a warning.</summary>
    ValueTask<bool> WriteAsync(IReadOnlyList<RowData> rows, CancellationToken cancellationToken);

    /// <summary>Completes the file.</summary>
    ValueTask<ExportSummary> FinishAsync(CancellationToken cancellationToken);
}

/// <summary>Hands rows to <paramref name="onBlock"/> block by block: a query read again (<see cref="IDataAccess.ReadAllAsync"/>) or rows in memory.</summary>
public delegate Task RowReader(RowBlockHandler onBlock, CancellationToken cancellationToken);

/// <summary>
/// An export from its rows to its writer (WP-54): the selected rows of a grid, or all rows of its query read again –
/// with the names beside foreign keys looked up block by block before the block is written.
/// </summary>
public static class RowExport
{
    /// <summary>Rows already in memory (the selected rows), in blocks of <see cref="IDataAccess.BlockSize"/> – for progress and cancelling.</summary>
    public static RowReader FromRows(IReadOnlyList<RowData> rows) => async (onBlock, cancellationToken) =>
    {
        foreach (var block in rows.Chunk(IDataAccess.BlockSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await onBlock(block, NoLookup.Instance, cancellationToken))
            {
                return;
            }
        }
    };

    /// <param name="names">
    /// Names to look up for each block before it is written (the Excel columns beside foreign keys read them); null if the
    /// columns need none or have them already (the selected rows: the grid looked them up).
    /// </param>
    /// <param name="writer">Disposed at the end.</param>
    /// <param name="progress">Rows written so far, after each block.</param>
    public static async Task<ExportSummary> WriteAsync(
        RowReader read, IExportWriter writer, DisplayNames? names, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        await using (writer)
        {
            var failures = new List<NameLookupFailure>();
            await ReadAsync(read, async (block, lookup, write, ct) =>
            {
                if (names is { IsEmpty: false })
                {
                    failures.AddRange(await names.FillAsync(lookup, block.Select(r => r.Values), ct));
                }

                var more = await write(() => writer.WriteAsync(block, ct).AsTask());
                progress?.Report(writer.Rows);
                return more;
            }, cancellationToken);

            var summary = await writer.FinishAsync(cancellationToken);
            return failures.Count == 0
                ? summary
                : summary with { Warnings = [.. summary.Warnings, .. failures.Select(f => f.Warning)], Failures = [.. failures.Select(f => f.Error)] };
        }
    }

    /// <summary>
    /// Reads, and comes back only once no block is being written any more: a read is let go at once when it is cancelled or its
    /// session given up, while its thread may still write – the file was then closed under it, and that error took the place of
    /// the cancel (deep review 3.83.0 copy-export-restore, A30). Waits for the file only, never for the database.
    /// </summary>
    private static async Task ReadAsync(
        RowReader read, Func<IReadOnlyList<RowData>, IRowLookup, Func<Func<Task<bool>>, Task<bool>>, CancellationToken, Task<bool>> onBlock,
        CancellationToken cancellationToken)
    {
        var gate = new Lock();
        Task<bool> writing = Task.FromResult(true);
        var over = false;
        Task<bool> Write(Func<Task<bool>> write)
        {
            lock (gate)
            {
                return over ? Task.FromCanceled<bool>(new CancellationToken(canceled: true)) : writing = write();
            }
        }

        try
        {
            await read((block, lookup, ct) => onBlock(block, lookup, Write, ct), cancellationToken);
        }
        finally
        {
            lock (gate)
            {
                over = true;
            }

            await writing.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>Rows in memory have no session to look anything up in.</summary>
    private sealed class NoLookup : IRowLookup
    {
        public static readonly NoLookup Instance = new();

        public Task<IReadOnlyList<LookupRow>> LookupAsync(
            Schema.TableDetails target, int keyColumn, IReadOnlyList<int> displayColumns, IReadOnlyList<object> keys, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Rows in memory are exported with the names the grid looked up.");
    }
}
