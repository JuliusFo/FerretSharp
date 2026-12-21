using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;

namespace FerretSharp.Core.Query;

/// <summary>A warning on a name in the SQL editor, with the name it may mean (the quick fix).</summary>
/// <param name="Start">Offset in the editor's text.</param>
/// <param name="Fix">The text the quick fix puts in place of the name; null without one.</param>
/// <param name="FixTitle">The quick fix as the light bulb menu shows it; null without one.</param>
public sealed record SqlNameMarker(int Start, int Length, string Message, string? Fix, string? FixTitle);

/// <summary>
/// Names the schema cache does not know, marked while typing without a round trip (WP-108, ADR 0071) – a warning, not an
/// error: the cache may be old, and FerretSharp reads no SQL as Oracle does.
/// <list type="bullet">
/// <item>A table only of the own schema (unqualified, or with the own owner) and only once the schema is loaded; neither a
/// synonym, a common table expression, a database link, a table function nor one of Oracle's own objects (<c>DUAL</c>,
/// <c>ALL_…</c>, <c>V$…</c>) – the cache lists none of those.</item>
/// <item>A column only with a qualifier (<c>k.NAME</c>) that resolves to exactly one table whose structure the cache
/// already holds: nothing is read for a marker.</item>
/// <item>Never in PL/SQL, DDL or anything but queries and DML, never a pseudo column (<c>ROWID</c>, <c>NEXTVAL</c>) and never
/// a quoted name with lower case letters.</item>
/// </list>
/// The quick fix takes a C# name for its database name (<c>KundeId</c> → <c>KUNDE_ID</c>, <c>Kunde</c> → <c>KUNDEN</c>),
/// else the closest name by edit distance.
/// </summary>
public static class SqlNameMarkers
{
    /// <summary>A longer text gets no markers: they are worked out after every pause in typing.</summary>
    public const int MaxLength = 200_000;

    /// <summary>Prefixes and names of Oracle's own objects (dictionary views, <c>DUAL</c>): the cache never lists them.</summary>
    private static readonly string[] OraclePrefixes = ["ALL_", "USER_", "DBA_", "CDB_", "V$", "GV$", "V_$", "GV_$", "X$", "NLS_", "SESSION_", "ROLE_"];

    private static readonly HashSet<string> OracleNames = new(StringComparer.Ordinal)
    {
        "DUAL", "DICT", "DICTIONARY", "TAB", "TABS", "COLS", "CAT", "OBJ", "SYN", "SEQ", "IND", "CLU", "PLAN_TABLE", "GLOBAL_NAME",
        "PRODUCT_COMPONENT_VERSION",
    };

    /// <param name="text">The editor's text.</param>
    public static IReadOnlyList<SqlNameMarker> Markers(string text, SqlSchemaContext context)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxLength || context.Schema.LoadedAt is null)
        {
            return [];
        }

        var markers = new List<SqlNameMarker>();
        foreach (var statement in SqlScript.Split(text))
        {
            var names = SqlNames.Of(statement.Text);
            if (!names.ChecksNames)
            {
                continue;
            }

            foreach (var use in names.Tables)
            {
                if (UnknownTable(names, use, context) is { } marker)
                {
                    markers.Add(marker with { Start = statement.Start + marker.Start });
                }
            }

            for (var i = 0; i < names.Tokens.Count; i++)
            {
                if (UnknownColumn(names, i, context) is { } marker)
                {
                    markers.Add(marker with { Start = statement.Start + marker.Start });
                }
            }
        }

        return markers;
    }

    private static SqlNameMarker? UnknownTable(SqlNames names, SqlTableUse use, SqlSchemaContext context)
    {
        var schema = context.Schema;
        var reference = use.Reference;
        var i = names.IndexOf(use.Name);
        if (i < 0 || !names.IsLocalTable(use) || names.IsSymbol(i + 1, "(") || names.IsQuotedLowercase(i)
            || (reference.Owner is { } owner && owner != schema.Owner) || IsOracles(reference.Name)
            || SqlCompletion.Resolve(schema, reference) is not null)
        {
            return null;
        }

        var written = names.Tokens[i];
        var fix = TableFix(reference, schema, context.Mapping) is { } name ? Written(name, written) : null;
        var message = TextFormat.Format(QueryText.Marker_UnknownTable, reference.Name);
        return Marker(written, fix, message);
    }

    private static SqlNameMarker? UnknownColumn(SqlNames names, int i, SqlSchemaContext context)
    {
        if (names.Tokens[i].Kind is not (SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier) || names.NameAt(i) is not { } name
            || names.QualifierOf(i) is not { } qualifier || names.IsSymbol(i + 1, "(") || names.IsSymbol(i + 1, ".")
            || names.IsPseudoColumn(i) || names.IsQuotedLowercase(i) || names.UseAt(i) is not null
            || names.TableOf(qualifier, context.Schema) is not { } table
            || context.Schema.TryGetLoadedDetails(table.Ref) is not { } details || details.IndexOf(name) >= 0)
        {
            return null;
        }

        var written = names.Tokens[i];
        var fix = ColumnFix(name, written, details, context.Present(details)) is { } column ? Written(column, written) : null;
        var message = TextFormat.Format(QueryText.Marker_UnknownColumn, table.DisplayName, name);
        return Marker(written, fix, message);
    }

    private static SqlNameMarker Marker(SqlToken written, string? fix, string message) =>
        fix is null
            ? new SqlNameMarker(written.Start, written.Length, message, null, null)
            : new SqlNameMarker(written.Start, written.Length, message + " " + TextFormat.Format(QueryText.Marker_DidYouMean, fix), fix,
                TextFormat.Format(QueryText.Marker_Fix, fix));

    private static bool IsOracles(string name) =>
        OracleNames.Contains(name) || OraclePrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));

    /// <summary>
    /// The table a name may mean: the table of an entity (short name or DbSet, <c>Kunde</c>, <c>Kunden</c>) the name stands
    /// for, else the closest name of the own schema and its synonyms.
    /// </summary>
    private static string? TableFix(SqlTableReference reference, SchemaCache schema, ClrModelMapping? mapping)
    {
        // A name of the own schema, as it can be written in place of the one there: a synonym or own table without owner,
        // with an owner only the own tables.
        var candidates = schema.Tables
            .Where(t => reference.Owner is null ? t.Synonym is not null || t.Owner == schema.Owner : t.Owner == schema.Owner && t.Synonym is null)
            .ToList();
        if (mapping is not null)
        {
            foreach (var entity in mapping.Entities)
            {
                if ((string.Equals(ClrModelMapping.ShortName(entity.Entity.ClrType), reference.Name, StringComparison.OrdinalIgnoreCase)
                     || string.Equals(entity.Entity.DbSet, reference.Name, StringComparison.OrdinalIgnoreCase))
                    && candidates.FirstOrDefault(t => t.Ref == entity.Table.Ref) is { } table)
                {
                    return reference.Owner is null ? table.DisplayName : table.Name;
                }
            }
        }

        return Closest(reference.Name, candidates.Select(t => reference.Owner is null ? t.DisplayName : t.Name));
    }

    /// <summary>The column a name may mean: the one whose property has that name (<c>KundeId</c>), else the closest.</summary>
    private static string? ColumnFix(string name, SqlToken written, TableDetails details, TablePresentation presentation)
    {
        for (var c = 0; c < details.Columns.Count; c++)
        {
            if (presentation.PropertyOf(c) is { } property && string.Equals(property.Name, written.Value, StringComparison.OrdinalIgnoreCase))
            {
                return details.Columns[c].Name;
            }
        }

        return Closest(name, details.Columns.Select(c => c.Name));
    }

    /// <summary>
    /// The name closest to <paramref name="name"/> by edit distance (swaps count once): at most one edit for a short name,
    /// two for a longer one; the first of equally close ones. Null if none is that close.
    /// </summary>
    internal static string? Closest(string name, IEnumerable<string> candidates)
    {
        var allowed = name.Length <= 4 ? 1 : 2;
        string? best = null;
        var bestDistance = allowed + 1;
        foreach (var candidate in candidates)
        {
            if (Math.Abs(candidate.Length - name.Length) > allowed || candidate == name)
            {
                continue;
            }

            var distance = ScriptHeaderHelp.Distance(name, candidate);
            if (distance < bestDistance)
            {
                (best, bestDistance) = (candidate, distance);
            }
        }

        return best;
    }

    /// <summary>
    /// A dictionary name as it replaces what was written: quoted where Oracle needs it, in lower case if the written name
    /// was (<c>kunde_idd</c> → <c>kunde_id</c>).
    /// </summary>
    private static string Written(string name, SqlToken written)
    {
        var quoted = SqlCompletion.Quote(name);
        return written.Kind == SqlTokenKind.Word && written.Value == written.Value.ToLowerInvariant() ? SqlCompletion.LowerUnquoted(quoted) : quoted;
    }
}
