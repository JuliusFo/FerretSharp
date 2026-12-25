using System.Globalization;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using static FerretSharp.Core.Oracle.OracleReading;

namespace FerretSharp.Core.Oracle;

/// <summary>Synonyms on an object, the private synonyms of a schema and the names a new one cannot take (WP-68).</summary>
public sealed partial class OracleSchemaReader
{
    // Private ones first, then the public ones; a synonym over a database link points at another database's object. Filtered
    // by the target, not by OWNER (the rule of the ALL_* views): the private synonyms of every schema are wanted. Oracle has no
    // index on a synonym's target, so this reads all synonyms of the database, once per opening of the view. Not measured on a
    // large database: reading the public synonyms on connecting took 0.5–0.8 s warm with 27,889 of them (docs/architecture.md
    // 1.3) – the closest figure (review of WP-68).
    private const string SynonymsOnSql = """
        SELECT owner, synonym_name
          FROM all_synonyms
         WHERE table_owner = :owner AND table_name = :name AND db_link IS NULL
         ORDER BY CASE owner WHEN 'PUBLIC' THEN 1 ELSE 0 END, owner, synonym_name
        """;

    // The kinds of object a synonym can point at (not a package body, index or trigger of the same name); one row per
    // synonym. A materialized view is a TABLE and a MATERIALIZED VIEW in ALL_OBJECTS – the latter names it (review of WP-68:
    // the type showed TABLE). The synonym's own row in ALL_OBJECTS turns INVALID when its target is dropped – a target that
    // never existed leaves it VALID (WP-68, measured against Oracle 23). For another schema, ALL_SYNONYMS shows only synonyms
    // whose target the session may access.
    private const string SchemaSynonymsSql = """
        SELECT s.synonym_name, s.table_owner, s.table_name, s.db_link,
               NVL(MAX(CASE o.object_type WHEN 'MATERIALIZED VIEW' THEN o.object_type END), MAX(o.object_type)) AS target_type,
               MAX(CASE so.status WHEN 'INVALID' THEN 1 ELSE 0 END) AS invalid,
               MAX(CASE WHEN u.username IS NULL THEN 0 ELSE 1 END) AS owner_exists,
               MAX(CASE WHEN s.table_owner = USER THEN 1 ELSE 0 END) AS own_target
          FROM all_synonyms s
          LEFT JOIN all_objects o
            ON s.db_link IS NULL AND o.owner = s.table_owner AND o.object_name = s.table_name
           AND o.object_type IN ('TABLE', 'VIEW', 'MATERIALIZED VIEW', 'SEQUENCE', 'SYNONYM', 'PACKAGE', 'PROCEDURE', 'FUNCTION',
                                 'TYPE', 'OPERATOR', 'JAVA CLASS')
          LEFT JOIN all_objects so
            ON so.owner = s.owner AND so.object_name = s.synonym_name AND so.object_type = 'SYNONYM'
          LEFT JOIN all_users u
            ON u.username = s.table_owner
         WHERE s.owner = :owner
         GROUP BY s.synonym_name, s.table_owner, s.table_name, s.db_link
         ORDER BY s.synonym_name
        """;

    // Private synonyms share namespace 1 with tables, views, sequences, PL/SQL and types (ORA-00955); public ones are the
    // objects of PUBLIC, all synonyms.
    private const string NameTakenSql = """
        SELECT object_type
          FROM all_objects
         WHERE owner = :owner AND object_name = :name AND namespace = 1 AND ROWNUM = 1
        """;

    // {0} takes the binds of the names, {1} those of the owners. A synonym counts only with a target that is there (or over a database link, where
    // nobody can say): one whose table was dropped finds nothing.
    private const string ExistingSql = """
        SELECT DISTINCT o.owner, o.object_name, NULL AS target_owner, NULL AS target_name
          FROM all_objects o
         WHERE o.owner IN ({1}) AND o.object_name IN ({0})
           AND o.object_type IN ('TABLE', 'VIEW', 'MATERIALIZED VIEW')
        UNION ALL
        SELECT s.owner, s.synonym_name, NVL2(s.db_link, NULL, s.table_owner), NVL2(s.db_link, NULL, s.table_name)
          FROM all_synonyms s
         WHERE s.owner IN ({1}, 'PUBLIC') AND s.synonym_name IN ({0})
           AND (s.db_link IS NOT NULL
                OR EXISTS (SELECT 1 FROM all_objects t
                            WHERE t.owner = s.table_owner AND t.object_name = s.table_name
                              AND t.object_type IN ('TABLE', 'VIEW', 'MATERIALIZED VIEW', 'SYNONYM')))
        """;

    /// <summary>Names per statement of <see cref="GetExistingAsync"/>; an IN list ends at 1000.</summary>
    private const int ExistingNames = 500;

    public async Task<IReadOnlyList<ExistingName>> GetExistingAsync(IReadOnlyCollection<TableRef> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        var asked = names.ToHashSet();
        var existing = new HashSet<ExistingName>();
        foreach (var (sql, binds) in ExistingStatements(asked))
        {
            existing.UnionWith(await session.ReadListAsync(sql, binds,
                reader => new ExistingName(new TableRef(reader.GetString(0), reader.GetString(1)),
                    Text(reader, 2) is { } owner && Text(reader, 3) is { } name ? new TableRef(owner, name) : null), cancellationToken));
        }

        // A statement asks for all its names in all its schemas.
        return [.. existing.Where(e => e.Name.Owner == SynonymInfo.PublicOwner || asked.Contains(e.Name))];
    }

    /// <summary>
    /// The statements that look the names up: as many as the names need, however many schemas they are in – a model file with a
    /// schema per entity made one round trip each (code review of R21, 4).
    /// </summary>
    internal static IEnumerable<(string Sql, IReadOnlyList<QueryParameter> Binds)> ExistingStatements(IEnumerable<TableRef> names)
    {
        foreach (var part in names.OrderBy(n => n.Owner, StringComparer.Ordinal).Chunk(ExistingNames))
        {
            var objects = Binds("n", part.Select(n => n.Name));
            var owners = Binds("o", part.Select(n => n.Owner));
            yield return (string.Format(CultureInfo.InvariantCulture, ExistingSql, List(objects), List(owners)), [.. objects, .. owners]);
        }

        static QueryParameter[] Binds(string prefix, IEnumerable<string> values) =>
            [.. values.Distinct(StringComparer.Ordinal).Select((v, i) => new QueryParameter(prefix + i.ToString(CultureInfo.InvariantCulture), v))];

        static string List(QueryParameter[] binds) => string.Join(", ", binds.Select(b => ":" + b.Name));
    }

    public async Task<IReadOnlyList<SynonymInfo>> GetSynonymsAsync(TableRef target, CancellationToken cancellationToken) =>
        await session.ReadListAsync(SynonymsOnSql, [new("owner", target.Owner), new("name", target.Name)],
            reader => new SynonymInfo(reader.GetString(0), reader.GetString(1)), cancellationToken);

    public async Task<IReadOnlyList<SchemaSynonym>> GetSchemaSynonymsAsync(string owner, CancellationToken cancellationToken) =>
        await session.ReadListAsync(SchemaSynonymsSql, [new("owner", owner)], reader =>
        {
            var (targetOwner, dbLink, targetType) = (Text(reader, 1), Text(reader, 3), Text(reader, 4));
            var state = SchemaSynonym.StateOf(
                overDbLink: dbLink is not null,
                targetVisible: targetType is not null,
                synonymInvalid: Int(reader, 5) == 1,
                targetOwnerExists: Int(reader, 6) == 1,
                targetInOwnSchema: Int(reader, 7) == 1);
            return new SchemaSynonym(owner, reader.GetString(0), targetOwner, reader.GetString(2), dbLink, dbLink is null ? targetType : null, state);
        }, cancellationToken, many: true);

    public Task<string?> GetNameTakenAsync(string owner, string name, CancellationToken cancellationToken) =>
        session.ExecuteReaderAsync(NameTakenSql, [new("owner", owner), new("name", name)], async (reader, ct) =>
            await reader.ReadAsync(ct) ? reader.GetString(0) : null, cancellationToken);
}
