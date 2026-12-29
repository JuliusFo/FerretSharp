using System.Text.Json;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.IO;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Settings;

namespace FerretSharp.Core.Schema;

/// <summary>
/// What the user saw of a schema last (WP-47, "since your last visit"): the structure as read for a comparison, the own
/// PL/SQL units and the keys of the C# model report's entries. Changes are counted against it until the user looks at them.
/// </summary>
/// <param name="Owner">The schema, exactly as in the dictionary.</param>
/// <param name="SeenAt">When the user saw it (the changes are "since" then).</param>
/// <param name="Snapshot">Tables, views and materialized views with columns, constraints and indexes.</param>
/// <param name="PlSqlObjects">The schema's own PL/SQL units (no synonym targets).</param>
/// <param name="ModelIssues">
/// The keys of the model report's entries (<see cref="ClrModel.ModelReportIssues"/>); null if no C# model was known then –
/// the next one known counts as seen, not as new.
/// </param>
public sealed record SeenState(
    string Owner,
    DateTimeOffset SeenAt,
    SchemaSnapshot Snapshot,
    IReadOnlyList<PlSqlObjectSummary> PlSqlObjects,
    IReadOnlyList<string>? ModelIssues);

/// <summary>
/// What was read of a schema last (WP-120), looked at or not: each check is compared with it and writes the differences into the history
/// (<see cref="SchemaHistoryStore"/>). Compared with <see cref="SeenState"/>, a change would stand there again with every check until the user looks.
/// </summary>
/// <param name="Owner">The schema, exactly as in the dictionary.</param>
/// <param name="CheckedAt">The last check that found the structure to be this one, by the clock here.</param>
/// <param name="Stamps">
/// The objects just before the structure was read (<see cref="ISchemaReader.GetObjectStampsAsync"/>): as long as they stay, so does the structure. Null if they could not be read.
/// </param>
public sealed record LastReadState(
    string Owner,
    DateTimeOffset CheckedAt,
    SchemaSnapshot Snapshot,
    IReadOnlyList<PlSqlObjectSummary> PlSqlObjects,
    IReadOnlyList<ObjectStamp>? Stamps);

/// <summary>
/// The schema of each connection as read last (<see cref="SchemaState"/>, WP-47), its structure (<see cref="LastReadState"/>, WP-120) and what the user saw of it
/// (<see cref="SeenState"/>), one file each per connection in the cache folder. A cache: a file that is missing, broken,
/// newer or of another schema counts as none, and the schema is read as before; a file that cannot be written leaves
/// connecting as it was. Both settings are read at each use (<see cref="AppSettings.SchemaFromCache"/>,
/// <see cref="AppSettings.SinceLastVisit"/>).
/// </summary>
public sealed class SchemaStateStore(string directory, AppSettingsService? settings = null)
{
    public const int CurrentVersion = 1;

    /// <summary>Writing and forgetting, one after the other: a check that ends after its connection was deleted must not bring a file back.</summary>
    private readonly FileGate _gate = new();

    /// <summary>Connections deleted in this run. Used inside the gate.</summary>
    private readonly HashSet<Guid> _deleted = [];

    /// <summary>
    /// The version of <see cref="SeenFile"/> and <see cref="ReadFile"/>, which hold the same structure: 2 since the structure holds INVISIBLE columns (WP-119), 3 since it holds NOT NULL
    /// rules the column does not show and leaves out materialized view logs (review 3.83.0 schema-compare-audit), 4 since it names its
    /// database and login and lists the triggers of another schema a user without rights on it sees (review 3.84.0 schema-objects). An older one
    /// counts as nothing seen – all of these would be reported as changes.
    /// </summary>
    public const int CurrentSeenVersion = 4;

    public string Directory { get; } = directory;

    /// <summary>Connecting starts with the schema read last (on without settings, as in tests).</summary>
    public bool UseCache => settings?.Current.SchemaFromCache ?? true;

    /// <summary>After connecting, the structure is compared with what the user saw last.</summary>
    public bool UseSinceLastVisit => settings?.Current.SinceLastVisit ?? true;

    public string StatePath(Guid connection) => Path.Combine(Directory, $"{connection:N}.json");

    public string SeenPath(Guid connection) => Path.Combine(Directory, $"{connection:N}.seen.json");

    public string ReadPath(Guid connection) => Path.Combine(Directory, $"{connection:N}.read.json");

    /// <summary>
    /// What a file of the profile is about: its database and login. After the connection was pointed at another one, the explorer showed the
    /// objects of the old, and "since your last visit" compared two databases (deep review 3.84.0 schema-objects, A22).
    /// </summary>
    public static string SourceOf(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return $"{OracleIdentifier.Normalize(profile.User)}@{profile.Address.Display}";
    }

    /// <summary>The schema of <paramref name="owner"/> as read last for the connection; null if there is none to use.</summary>
    /// <param name="source">The database and login it must be of (<see cref="SourceOf"/>); a file that names none is taken.</param>
    public async Task<SchemaState?> ReadAsync(Guid connection, string owner, string source, CancellationToken cancellationToken)
    {
        var read = await VersionedJsonFile.ReadAsync<StateFile>(StatePath(connection), CurrentVersion, JsonFiles.Compact, cancellationToken,
            complete: f => f.State is { } state && IsComplete(state));
        return read is { State: JsonFileState.Ok, Document: { State: { } state } file } && string.Equals(state.Owner, owner, StringComparison.Ordinal)
            && (file.Source is null || file.Source == source)
            ? state
            : null;
    }

    /// <summary>
    /// The file holds what <see cref="SchemaCache.Fill"/> needs: no list or entry null, no name null or empty, no object
    /// twice, a foreign key with as many columns on both sides (a file edited by hand or cut short; review WP-47). The JSON
    /// reader does not check this: the records' names are not nullable only for the compiler.
    /// </summary>
    internal static bool IsComplete(SchemaState state)
    {
        // Not a name Oracle has (a quote, NUL): quoting it throws where the object is shown.
        static bool Named(string? owner, string? name) => !string.IsNullOrEmpty(owner) && !string.IsNullOrEmpty(name)
            && OracleIdentifier.Problem(owner) is null && OracleIdentifier.Problem(name) is null;
        static bool Columns(IReadOnlyList<string>? columns) => columns is not null && columns.All(c => !string.IsNullOrEmpty(c));

        if (state.Owner is null || state.Tables is null || state.PlSqlObjects is null || state.ForeignKeys is null || state.PrimaryKeys is null)
        {
            return false;
        }

        return state.Tables.All(t => t is not null && Named(t.Owner, t.Name) && (t.Synonym is null || Named(t.Synonym.Owner, t.Synonym.Name)))
            && state.Tables.Select(t => t.Ref).Distinct().Count() == state.Tables.Count
            && state.PlSqlObjects.All(o => o is not null && Named(o.Owner, o.Name) && o.Status is not null && (o.Synonym is null || Named(o.Synonym.Owner, o.Synonym.Name)))
            && state.PlSqlObjects.Select(o => o.Ref).Distinct().Count() == state.PlSqlObjects.Count
            && state.ForeignKeys.All(f => f is not null && f.Name is not null && f.From is not null && f.To is not null && Named(f.From.Owner, f.From.Name)
                && Named(f.To.Owner, f.To.Name) && Columns(f.FromColumns) && Columns(f.ToColumns) && f.FromColumns.Count == f.ToColumns.Count)
            && state.PrimaryKeys.All(k => k is not null && k.Table is not null && Named(k.Table.Owner, k.Table.Name) && Columns(k.Columns))
            && (state.KeyNamedColumns is null // a file from before WP-87: no inferred relationships until the next read
                || state.KeyNamedColumns.All(c => c is not null && c.Table is not null && Named(c.Table.Owner, c.Table.Name) && !string.IsNullOrEmpty(c.Column)))
            && (state.OtherSynonyms is null // a file from before R29
                || state.OtherSynonyms.All(s => s is not null && s.Synonym is not null && Named(s.Synonym.Owner, s.Synonym.Name) && Named(s.Owner, s.Name)));
    }

    /// <summary>The same for what the comparison needs of a seen state: every object with its name and lists, no null entry.</summary>
    internal static bool IsComplete(SeenState seen) =>
        seen.Owner is not null && IsComplete(seen.Snapshot, seen.PlSqlObjects) && (seen.ModelIssues is null || seen.ModelIssues.All(k => k is not null));

    /// <inheritdoc cref="IsComplete(SeenState)"/>
    internal static bool IsComplete(LastReadState read) =>
        read.Owner is not null && IsComplete(read.Snapshot, read.PlSqlObjects)
        && (read.Stamps is null || read.Stamps.All(s => s is { Name: not null, Type: not null, Status: not null }));

    private static bool IsComplete(SchemaSnapshot? structure, IReadOnlyList<PlSqlObjectSummary>? units)
    {
        if (structure is not { Owner: not null, Objects: not null } snapshot || units is null)
        {
            return false;
        }

        return snapshot.Objects.All(o => o is not null && o.Name is not null
                && o.Columns is not null && o.Columns.All(c => c is not null && c.Name is not null && c.DataType is not null)
                && o.Constraints is not null && o.Constraints.All(c => c is not null && c.Name is not null && c.Columns is not null && c.ReferencedColumns is not null)
                && o.Indexes is not null && o.Indexes.All(i => i is not null && i.Name is not null && i.Columns is not null && i.Columns.All(c => c is not null && c.Name is not null) && i.IndexType is not null && i.Status is not null))
            && snapshot.Objects.Select(o => o.Name).Distinct(StringComparer.Ordinal).Count() == snapshot.Objects.Count
            && units.All(o => o is not null && o.Owner is not null && o.Name is not null && o.Status is not null);
    }

    /// <summary>Keeps <paramref name="state"/> for the next connect (only while <see cref="UseCache"/>); false if the file could not be written.</summary>
    public Task<bool> SaveAsync(Guid connection, SchemaState state, string source, CancellationToken cancellationToken) =>
        UseCache ? WriteAsync(connection, StatePath(connection), new StateFile(CurrentVersion, state, source), cancellationToken) : Task.FromResult(true);

    /// <summary>What the user saw last of <paramref name="owner"/> on the connection; null if nothing (or the file cannot be used).</summary>
    /// <param name="source">The database and login it must be of (<see cref="SourceOf"/>).</param>
    /// <exception cref="IOException">
    /// The file is there but cannot be read now (a virus scanner, a backup): taken for "nothing seen", the state of now replaced it and the
    /// changes collected until then were gone (deep review 3.84.0 schema-objects, A10).
    /// </exception>
    public async Task<SeenState?> ReadSeenAsync(Guid connection, string owner, string source, CancellationToken cancellationToken)
    {
        var read = await VersionedJsonFile.ReadAsync<SeenFile>(SeenPath(connection), CurrentSeenVersion, JsonFiles.Compact, cancellationToken,
            complete: f => f.Version >= CurrentSeenVersion && f.Seen is { } seen && IsComplete(seen));
        return Document(read) is { Seen: { } seen } file && string.Equals(seen.Owner, owner, StringComparison.Ordinal) && file.Source == source ? seen : null;
    }

    private static T? Document<T>(JsonFileRead<T> read)
        where T : class =>
        read.State == JsonFileState.Unreadable ? throw new IOException(read.Error?.Message, read.Error)
        : read.State == JsonFileState.Ok ? read.Document
        : null;

    /// <summary>The structure of <paramref name="owner"/> as read last on the connection; null if there is none to use.</summary>
    /// <inheritdoc cref="ReadSeenAsync"/>
    public async Task<LastReadState?> ReadLastAsync(Guid connection, string owner, string source, CancellationToken cancellationToken)
    {
        var read = await VersionedJsonFile.ReadAsync<ReadFile>(ReadPath(connection), CurrentSeenVersion, JsonFiles.Compact, cancellationToken,
            complete: f => f.Version >= CurrentSeenVersion && f.Read is { } last && IsComplete(last));
        return Document(read) is { Read: { } last } file && string.Equals(last.Owner, owner, StringComparison.Ordinal) && file.Source == source ? last : null;
    }

    /// <summary>Keeps the structure read last; false if the file could not be written.</summary>
    public Task<bool> SaveLastAsync(Guid connection, LastReadState read, string source, CancellationToken cancellationToken) =>
        WriteAsync(connection, ReadPath(connection), new ReadFile(CurrentSeenVersion, read, source), cancellationToken);

    /// <summary>Keeps what the user saw; false if the file could not be written.</summary>
    public Task<bool> SaveSeenAsync(Guid connection, SeenState seen, string source, CancellationToken cancellationToken) =>
        WriteAsync(connection, SeenPath(connection), new SeenFile(CurrentSeenVersion, seen, source), cancellationToken);

    /// <summary>Removes the files of a connection (it was deleted), also one a crash left half written.</summary>
    /// <returns>
    /// The files that could not be removed: nobody writes them any more, and they hold definitions of the schema (deep review 3.86.0
    /// schema-objects, A12).
    /// </returns>
    public Task<IReadOnlyList<string>> ForgetAsync(Guid connection) => _gate.SaveAsync(() =>
    {
        _deleted.Add(connection);
        List<string> left = [];
        foreach (var path in new[] { StatePath(connection), SeenPath(connection), ReadPath(connection) }.SelectMany(p => new[] { p, p + ".tmp" }))
        {
            try
            {
                File.Delete(path);
            }
            catch (DirectoryNotFoundException)
            {
                // Nothing was ever kept.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left.Add(path);
            }
        }

        return Task.FromResult<IReadOnlyList<string>>(left);
    }, CancellationToken.None);

    /// <summary>The connection is there again (saved once more from another window), as <see cref="Workspaces.HistoryFileStore{TEntry}.AllowAsync"/>.</summary>
    public Task AllowAsync(Guid connection) => _gate.ReadAsync(() => Task.FromResult(_deleted.Remove(connection)), CancellationToken.None);

    private Task<bool> WriteAsync<T>(Guid connection, string path, T file, CancellationToken cancellationToken) =>
        _gate.SaveAsync(() => _deleted.Contains(connection) ? Task.FromResult(true) : WriteAsync(path, file, cancellationToken), cancellationToken);

    private static async Task<bool> WriteAsync<T>(string path, T file, CancellationToken cancellationToken)
    {
        try
        {
            await AtomicJsonFile.WriteAsync(path, file, JsonFiles.Compact, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private sealed record StateFile(int Version, SchemaState? State, string? Source = null);

    private sealed record ReadFile(int Version, LastReadState? Read, string? Source = null);

    private sealed record SeenFile(int Version, SeenState? Seen, string? Source = null);
}
