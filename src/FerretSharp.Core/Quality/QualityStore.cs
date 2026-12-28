using System.Text.Json.Serialization;
using FerretSharp.Core.IO;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Quality;

/// <summary>The last count of a relationship, as kept: numbers and the time, no values (decision of the user).</summary>
public sealed record RelationCount(TableRef From, IReadOnlyList<string> FromColumns, TableRef To, IReadOnlyList<string> ToColumns, long Rows, long Values, DateTimeOffset At)
{
    /// <summary>As <see cref="CheckedRelation.Key"/>.</summary>
    [JsonIgnore]
    public string Key => SchemaCache.PairsOf(new("", From, FromColumns, To, ToColumns, FkSource.Declared));
}

/// <summary>How many unknown values an enum column had when it was checked last.</summary>
public sealed record EnumCount(TableRef Table, string Column, int Unknown, DateTimeOffset At);

/// <summary>The sequences that were behind when they were checked last, by name.</summary>
public sealed record SequencesChecked(IReadOnlyList<string> Behind, DateTimeOffset At);

/// <summary>What the check found last on a connection (WP-43, decision of the user: only the last run, no history).</summary>
public sealed record QualityState(IReadOnlyList<RelationCount> Relations, IReadOnlyList<EnumCount> Enums, SequencesChecked? Sequences)
{
    public static readonly QualityState None = new([], [], null);
}

/// <summary>
/// The last results of the data quality check, one file per connection (<c>data-quality\{id}.json</c>). Not in the cache folder:
/// the number before cannot be read again. A missing or broken file means nothing was checked; one of a newer FerretSharp stays
/// as it is; one of another database or schema counts as none.
/// </summary>
public sealed class QualityStore(string directory)
{
    public const int CurrentVersion = 1;

    private readonly FileGate _gate = new();

    /// <summary>Used inside the gate, like <see cref="_deleted"/>.</summary>
    private readonly Dictionary<Guid, StateFile<QualityFile>> _files = [];

    /// <summary>
    /// What a file held that could not be read when the results were loaded, by connection: whoever saves does not know it, so every save takes it
    /// along (review WP-43, second pass: only the first did, the next wrote over it).
    /// </summary>
    private readonly Dictionary<Guid, (string Source, string Owner, QualityState State)> _held = [];

    /// <summary>Connections deleted in this run: a check that ends after it must not bring their file back.</summary>
    private readonly HashSet<Guid> _deleted = [];

    public string Directory { get; } = directory;

    /// <param name="source">The database and login the results must be of (<see cref="SchemaStateStore.SourceOf"/>).</param>
    /// <param name="owner">The schema they must be of.</param>
    public Task<QualityState> ReadAsync(Guid connection, string source, string owner, CancellationToken cancellationToken) =>
        _gate.ReadAsync(async () =>
        {
            var document = await FileOf(connection).ReadAsync(cancellationToken);
            if (!FileOf(connection).IsUnread)
            {
                _held.Remove(connection); // the caller knows it now
            }

            return document is { } file && file.Source == source && file.Owner == owner ? Readable(file) : QualityState.None;
        }, cancellationToken);

    /// <returns>False if it could not be written: the results count until the app closes.</returns>
    public Task<bool> SaveAsync(Guid connection, string source, string owner, QualityState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        return _gate.SaveAsync(async () =>
        {
            if (_deleted.Contains(connection))
            {
                return true;
            }

            var file = FileOf(connection);
            if (file.IsUnread)
            {
                // Held by a backup when it was read: what it has and the state does not is kept, nobody can read it again (review WP-43, 9).
                if (await file.ReadAsync(cancellationToken) is { } before && before.Source == source && before.Owner == owner)
                {
                    _held[connection] = (source, owner, Readable(before));
                }
            }

            if (_held.TryGetValue(connection, out var held) && held.Source == source && held.Owner == owner)
            {
                state = Merged(held.State, state);
            }

            return await file.WriteAsync(new(CurrentVersion, source, owner, state.Relations, state.Enums, state.Sequences), cancellationToken);
        }, cancellationToken);
    }

    /// <summary>The connection was deleted.</summary>
    /// <returns>The file if it could not be removed.</returns>
    public Task<IReadOnlyList<string>> DeleteAsync(Guid connection, CancellationToken cancellationToken) =>
        _gate.SaveAsync<IReadOnlyList<string>>(() =>
        {
            _deleted.Add(connection);
            _files.Remove(connection);
            _held.Remove(connection);
            try
            {
                File.Delete(PathOf(connection));
            }
            catch (DirectoryNotFoundException)
            {
                // nothing was ever checked
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Task.FromResult<IReadOnlyList<string>>([PathOf(connection)]);
            }

            return Task.FromResult<IReadOnlyList<string>>([]);
        }, cancellationToken);

    /// <summary>The connection is there again (saved once more from another window), as <see cref="Workspaces.HistoryFileStore{TEntry}.AllowAsync"/>.</summary>
    public Task AllowAsync(Guid connection, CancellationToken cancellationToken) =>
        _gate.ReadAsync(() => Task.FromResult(_deleted.Remove(connection)), cancellationToken);

    private string PathOf(Guid connection) => Path.Combine(Directory, $"{connection:N}.json");

    private StateFile<QualityFile> FileOf(Guid connection) =>
        _files.TryGetValue(connection, out var file) ? file : _files[connection] = new(PathOf(connection), CurrentVersion);

    private static QualityState Merged(QualityState before, QualityState now) => new(
        [.. now.Relations.Concat(before.Relations).DistinctBy(r => r.Key)],
        [.. now.Enums.Concat(before.Enums).DistinctBy(e => (e.Table, e.Column))],
        now.Sequences ?? before.Sequences);

    /// <summary>Entries edited by hand without a name, with columns that do not pair or a number below zero are left out.</summary>
    private static QualityState Readable(QualityFile file)
    {
        static bool Named(TableRef? table) => !string.IsNullOrEmpty(table?.Owner) && !string.IsNullOrEmpty(table.Name);
        return new(
            [
                .. (file.Relations ?? []).Where(r => r is not null && Named(r.From) && Named(r.To) && r.FromColumns is { Count: > 0 } && r.ToColumns is not null
                    && r.FromColumns.Count == r.ToColumns.Count && r.FromColumns.Concat(r.ToColumns).All(c => !string.IsNullOrEmpty(c)) && r.Rows >= 0),
            ],
            [.. (file.Enums ?? []).Where(e => e is not null && Named(e.Table) && !string.IsNullOrEmpty(e.Column) && e.Unknown >= 0)],
            file.Sequences is { Behind: { } behind } sequences ? sequences with { Behind = [.. behind.Where(n => !string.IsNullOrEmpty(n))] } : null);
    }

    private sealed record QualityFile(
        int Version, string? Source, string? Owner, IReadOnlyList<RelationCount>? Relations, IReadOnlyList<EnumCount>? Enums, SequencesChecked? Sequences);
}
