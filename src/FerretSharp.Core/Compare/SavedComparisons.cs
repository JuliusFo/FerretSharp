using FerretSharp.Core.Connections;
using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Compare;

/// <summary>A side of a schema comparison: a connection and the schema to read on it.</summary>
/// <param name="Schema">As typed (normalized when read, <c>erp</c> → <c>ERP</c>); null = the profile's schema.</param>
public sealed record CompareSide(Guid ConnectionId, string? Schema = null)
{
    /// <summary>The schema to read for <paramref name="profile"/>.</summary>
    public string OwnerFor(ConnectionProfile profile) =>
        string.IsNullOrWhiteSpace(Schema) ? profile.EffectiveSchema : Oracle.OracleIdentifier.Normalize(Schema);
}

/// <summary>
/// A comparison the user saved to open again (WP-20, decision of the user), e.g. "ERP: Dev/Test/Prod": its sides, the
/// reference and the filters.
/// </summary>
/// <param name="Reference">Index into <see cref="Sides"/>; null = no reference.</param>
/// <param name="Kinds">Kinds of rows shown; null = all.</param>
public sealed record SavedComparison(
    Guid Id,
    string Name,
    IReadOnlyList<CompareSide> Sides,
    int? Reference = null,
    bool ColumnOrder = false,
    bool OnlyDifferences = true,
    IReadOnlyList<CompareKind>? Kinds = null)
{
    public const int MaxNameLength = 60;

    public CompareOptions Options => new(Reference, ColumnOrder);
}

/// <summary>
/// The saved comparisons in <c>comparisons.json</c>. A missing file means none; a broken one is reported and not
/// overwritten until the user saves again.
/// </summary>
public sealed class ComparisonStore(string filePath)
{
    private const int CurrentVersion = 1;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly JsonFileWriter _writer = new(filePath);

    public async Task<IReadOnlyList<SavedComparison>> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await ReadAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Changes the list as the file has it now, in one go: two changes at the same time lost the first (two windows, a file
    /// blocked for a while; review 3.83.0 schema-compare-audit, A53). A file that cannot be read is never overwritten.
    /// </summary>
    /// <returns>The list as written.</returns>
    public async Task<IReadOnlyList<SavedComparison>> UpdateAsync(Func<IReadOnlyList<SavedComparison>, IReadOnlyList<SavedComparison>> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var changed = change(await ReadAsync(cancellationToken, toWrite: true));
            await _writer.WriteAsync(new Document(CurrentVersion, changed), JsonFiles.Options, cancellationToken);
            return changed;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<SavedComparison>> ReadAsync(CancellationToken cancellationToken, bool toWrite = false)
    {
        var read = await VersionedJsonFile.ReadAsync<Document>(filePath, CurrentVersion, JsonFiles.Options, cancellationToken);
        _writer.Read(read.State);
        return read.State switch
        {
            JsonFileState.Missing or JsonFileState.Empty => [],
            JsonFileState.Ok => (read.Document!.Comparisons ?? []).OfType<SavedComparison>().Select(Usable).ToList(), // null by hand
            // A file of a newer FerretSharp (used again after a downgrade) would lose what this version does not know.
            JsonFileState.Newer => throw new IOException(TextFormat.Format(toWrite ? CoreText.FileFromNewerVersionNotOverwritten : CoreText.FileFromNewerVersion, filePath, read.Version)),
            JsonFileState.Broken => throw new IOException(TextFormat.Format(CompareText.InvalidFile, filePath, read.Error!.Message), read.Error),
            _ => throw read.Error!, // unreadable: the page shows it
        };
    }

    /// <summary>
    /// Without what a file edited by hand may hold: no sides, a side that is null, a reference to none of them – the page threw on
    /// every visit until the app was restarted (review 3.83.0 schema-compare-audit, A47).
    /// </summary>
    private static SavedComparison Usable(SavedComparison saved)
    {
        var sides = (saved.Sides ?? []).OfType<CompareSide>().ToList();
        return saved with
        {
            Name = saved.Name ?? "",
            Sides = sides,
            Reference = saved.Reference is { } r && r >= 0 && r < sides.Count && sides.Count == saved.Sides?.Count ? r : null,
            Kinds = WithViewRows(saved.Kinds),
        };
    }

    /// <summary>
    /// A filter saved before WP-82 does not know the definition and status rows: they show with the views, as for a new
    /// filter that shows objects.
    /// </summary>
    internal static IReadOnlyList<CompareKind>? WithViewRows(IReadOnlyList<CompareKind>? kinds) =>
        kinds is not null && kinds.Any(k => k is CompareKind.View or CompareKind.MaterializedView)
        && !kinds.Contains(CompareKind.Definition) && !kinds.Contains(CompareKind.Status)
            ? [.. kinds, CompareKind.Definition, CompareKind.Status]
            : kinds;

    private sealed record Document(int Version, IReadOnlyList<SavedComparison?>? Comparisons);
}
