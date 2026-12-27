namespace FerretSharp.Core.Schema;

/// <summary>
/// What <see cref="SchemaCache.LoadAsync(IProgress{string}?, CancellationToken)"/> reads for a connection (WP-47): the object
/// lists of the explorer and the keys behind relationships. Kept per connection (<see cref="SchemaStateStore"/>) so the next
/// connect can show it at once while the schema is read again in the background. Column details are not part of it: they
/// are read per table as before, always from the database.
/// </summary>
/// <param name="Owner">The schema browsed, exactly as in the dictionary.</param>
/// <param name="ReadAt">When the dictionary was read.</param>
/// <param name="Tables">Own objects and synonym targets, as <see cref="SchemaCache.Tables"/>.</param>
/// <param name="PlSqlObjects">Own PL/SQL units and synonym targets, as <see cref="SchemaCache.PlSqlObjects"/>.</param>
/// <param name="ForeignKeys">The declared foreign keys of every schema that contributes objects.</param>
/// <param name="PrimaryKeys">The primary keys of those schemas.</param>
/// <param name="KeyNamedColumns">
/// The columns of the schema named like a single-column key, what relationships are inferred from (WP-87); null in a state
/// kept by an earlier version or when they could not be read (none until the schema is read again).
/// </param>
/// <param name="OtherSynonyms">
/// The synonyms besides the one each listed object is shown by (<see cref="OtherSynonym"/>); null in a state kept by an earlier version.
/// </param>
public sealed record SchemaState(
    string Owner,
    DateTimeOffset ReadAt,
    IReadOnlyList<TableSummary> Tables,
    IReadOnlyList<PlSqlObjectSummary> PlSqlObjects,
    IReadOnlyList<ForeignKeyInfo> ForeignKeys,
    IReadOnlyList<PrimaryKeyInfo> PrimaryKeys,
    IReadOnlyList<KeyNamedColumn>? KeyNamedColumns = null,
    IReadOnlyList<OtherSynonym>? OtherSynonyms = null);

/// <summary>
/// A further synonym of an object of another schema that is listed by another one (a private one wins): the object is found by it all the
/// same – by the C# model, the SQL editor and every search (deep review 3.84.0 schema-objects, A6).
/// </summary>
/// <param name="Kind">The kind of PL/SQL unit; null for a table or view.</param>
public sealed record OtherSynonym(SynonymInfo Synonym, string Owner, string Name, PlSqlKind? Kind);
