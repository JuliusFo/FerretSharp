using System.Text;

using FerretSharp.Core.Ddl;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Compare;

/// <summary>
/// The one-line definitions <see cref="SchemaDiff"/> compares (<see cref="CompareCell.Definition"/>). Two sides agree
/// exactly when their texts are equal, so everything that does not count (storage, tablespace, statistics, comments,
/// index status, generated names, the schema of a foreign key into the own schema) stays out of the text.
/// </summary>
internal static class CompareDefinitions
{
    /// <summary><c>TABLE</c>, <c>GLOBAL TEMPORARY TABLE</c>, <c>TABLE (IOT, PARTITIONED)</c>, <c>VIEW</c>, <c>MATERIALIZED VIEW</c>.</summary>
    public static string Object(ObjectSnapshot o)
    {
        var kind = o.Kind.ObjectType();

        var flags = new List<string>();
        if (o.IsIndexOrganized)
        {
            flags.Add("IOT");
        }

        if (o.Partitioned)
        {
            flags.Add("PARTITIONED");
        }

        if (o.External)
        {
            flags.Add("EXTERNAL");
        }

        var text = o.Temporary ? "GLOBAL TEMPORARY " + kind : kind;
        return flags.Count == 0 ? text : $"{text} ({string.Join(", ", flags)})";
    }

    /// <summary>
    /// <c>VARCHAR2(200 CHAR) NOT NULL DEFAULT 'x'</c>, <c>NUMBER(12) NOT NULL IDENTITY</c> (BY DEFAULT; <c>IDENTITY ALWAYS</c>),
    /// <c>NUMBER NULL VIRTUAL AS (A + B)</c>, <c>… INVISIBLE</c> (WP-119); views and materialized views only type, nullability and
    /// visibility. With
    /// <paramref name="position"/> (column order counts) <c> · #3</c> is appended.
    /// </summary>
    /// <param name="position">1-based place in the side's visible columns, null for an invisible one (not <see cref="ColumnInfo.Position"/>, which may have gaps).</param>
    /// <param name="owner">The side's schema: its prefix in an expression does not count, so sequence defaults of <c>ERP</c> and <c>ERP_TEST</c> agree.</param>
    public static string Column(ColumnInfo c, TableKind kind, int? position, string owner)
    {
        var text = new StringBuilder(c.DisplayType).Append(c.Nullable ? " NULL" : " NOT NULL");
        if (kind == TableKind.Table)
        {
            if (c.IsVirtual)
            {
                text.Append(" VIRTUAL AS (").Append(Normalize(c.Default ?? "", owner)).Append(')');
            }
            else if (c.IsIdentity)
            {
                // The default of an identity column is the NEXTVAL of its sequence ISEQ$$_<object id>: differs on every
                // database and says nothing. ALWAYS refuses values of the application, BY DEFAULT takes them (review of R8:
                // the comparison did not tell them apart).
                text.Append(c.IdentityAlways ? " IDENTITY ALWAYS" : c.DefaultOnNull ? " IDENTITY ON NULL" : " IDENTITY");
            }
            else if (Default(c.Default, owner) is { } expression)
            {
                text.Append(c.DefaultOnNull ? " DEFAULT ON NULL " : " DEFAULT ").Append(expression);
            }
        }

        if (c.IsInvisible)
        {
            text.Append(" INVISIBLE");
        }

        if (position is { } p)
        {
            text.Append(" · #").Append(p);
        }

        return text.ToString();
    }

    /// <summary>
    /// The query of a view or materialized view as compared (WP-82): <see cref="ViewText.Normalize"/>, then for a view
    /// <c>WITH READ ONLY</c> or <c>WITH CHECK OPTION</c> unless the text already ends so, for a materialized view its refresh
    /// clause and <c>ENABLE QUERY REWRITE</c> after a <c>·</c>. <c>…</c> marks a text cut at the LONG fetch limit; <c>?</c>
    /// one the dictionary did not show.
    /// </summary>
    /// <param name="owner">The side's schema: its prefix in the text does not count, so <c>ERP</c> and <c>ERP_TEST</c> agree.</param>
    public static string ViewDefinition(ObjectSnapshot o, string owner)
    {
        if (o.Definition is not { } definition)
        {
            return "?";
        }

        var text = new StringBuilder(ViewText.Normalize(definition, owner));
        if (o.DefinitionTruncated)
        {
            text.Append(" …");
        }

        var inText = o.ViewOption switch
        {
            ViewOption.ReadOnly => ViewText.EndsWith(definition, "WITH", "READ", "ONLY"),
            ViewOption.CheckOption => ViewText.HasCheckOption(definition),
            _ => false,
        };
        if (o.Options is { } options && !inText)
        {
            text.Append(o.MView is null ? " " : " · ").Append(options);
        }

        return text.ToString();
    }

    /// <summary><c>VALID</c> or <c>INVALID</c> (WP-82).</summary>
    public static string Status(ObjectSnapshot o) => o.Invalid ? "INVALID" : "VALID";

    /// <summary>
    /// The default expression normalized; null without one. <c>DEFAULT NULL</c> is no default: Oracle keeps the text
    /// <c>NULL</c> after <c>MODIFY … DEFAULT NULL</c>, the usual way to remove a default.
    /// </summary>
    public static string? Default(string? text, string owner)
    {
        var expression = text is null ? "" : Normalize(text, owner);
        return expression.Length == 0 || expression.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? null : expression;
    }

    /// <summary>
    /// What identifies a constraint whose name Oracle generated: <c>PRIMARY KEY (A, B)</c>, <c>UNIQUE (A)</c>,
    /// <c>FOREIGN KEY (X) REFERENCES T (Y)</c>, <c>CHECK (MENGE &gt; 0)</c>. Also the shown name of such a row.
    /// </summary>
    /// <param name="owner">The side's schema: references into it are written without owner, so <c>ERP</c> and <c>ERP_TEST</c> agree.</param>
    public static string ConstraintSignature(ConstraintInfo c, string owner) => c.Type switch
    {
        ConstraintType.PrimaryKey => $"PRIMARY KEY ({List(c.Columns)})",
        ConstraintType.Unique => $"UNIQUE ({List(c.Columns)})",
        ConstraintType.ForeignKey => $"FOREIGN KEY ({List(c.Columns)}) REFERENCES {Referenced(c.References, owner)} ({List(c.ReferencedColumns)})",
        ConstraintType.Check => $"CHECK ({Normalize(c.Condition ?? "", owner)})",
        _ => c.Type.ToString().ToUpperInvariant(),
    };

    /// <summary>The signature plus delete rule and state: <c>… ON DELETE CASCADE</c>, <c>DISABLED</c>, <c>NOVALIDATE</c>, <c>DEFERRABLE INITIALLY DEFERRED</c>.</summary>
    public static string Constraint(ConstraintInfo c, string owner)
    {
        var text = new StringBuilder(ConstraintSignature(c, owner));
        if (c.Type == ConstraintType.ForeignKey && c.OnDelete is { } rule)
        {
            text.Append(" ON DELETE ").Append(rule);
        }

        if (!c.Enabled)
        {
            text.Append(" DISABLED");
        }

        if (!c.Validated)
        {
            text.Append(" NOVALIDATE");
        }

        if (c.Deferrable)
        {
            text.Append(c.InitiallyDeferred ? " DEFERRABLE INITIALLY DEFERRED" : " DEFERRABLE");
        }

        return text.ToString();
    }

    /// <summary>
    /// What identifies an index whose name Oracle generated: its columns, <c>(A, B DESC, UPPER("NAME"))</c>. Uniqueness
    /// and type stay out, so an index that became unique shows as a difference, not as two rows.
    /// </summary>
    public static string IndexSignature(IndexInfo index, string owner) =>
        "(" + string.Join(", ", index.Columns.Select(c => (c.IsExpression ? Normalize(c.Name, owner) : c.Name) + (c.Descending ? " DESC" : ""))) + ")";

    /// <summary><c>UNIQUE INDEX (A)</c>, <c>BITMAP INDEX (A)</c>, <c>INDEX (A) REVERSE</c> – without <c>INVISIBLE</c>; also the shown name of a generated one.</summary>
    public static string IndexDescription(IndexInfo index, string owner)
    {
        var kind = index.IndexType.StartsWith("DOMAIN", StringComparison.Ordinal) ? "DOMAIN INDEX"
            : index.Unique ? "UNIQUE INDEX"
            : index.IndexType.Contains("BITMAP", StringComparison.Ordinal) ? "BITMAP INDEX"
            : "INDEX";
        var reverse = index.IndexType.EndsWith("/REV", StringComparison.Ordinal) ? " REVERSE" : "";
        return $"{kind} {IndexSignature(index, owner)}{reverse}";
    }

    /// <summary>The description plus <c>INVISIBLE</c>. Tablespace, status (UNUSABLE is a state) and partitioning do not count.</summary>
    public static string Index(IndexInfo index, string owner) => index.Visible ? IndexDescription(index, owner) : IndexDescription(index, owner) + " INVISIBLE";

    /// <summary>
    /// An expression as Oracle stored it (default, virtual column, check condition, index expression), as <see cref="ViewText.Normalize"/>
    /// writes a view's query: spaces, comments and the letter case outside literals and quoted names do not count (decision of the
    /// user, 2026-10-07: <c>sysdate</c> = <c>SYSDATE</c>), nor does the own schema. Only for comparing and showing – the DDL
    /// proposal copies the original text. A scanner of its own took <c>q'[it's A]'</c> for <c>q'[it's a]'</c> (review 3.83.0
    /// schema-compare-audit, A39).
    /// </summary>
    public static string Normalize(string expression, string owner) => ViewText.Normalize(expression, owner);

    /// <summary>The column's default was not read, or is as long as a LONG is read: not compared (review 3.83.0 schema-compare-audit, A43).</summary>
    public static bool IsUnknown(ColumnInfo? column) => column is { DefaultNotRead: true } or { Default.Length: >= OracleSession.LongFetchSize };

    /// <summary>A foreign key into a table the reader may not see, or a condition as long as a LONG is read (A12, A43).</summary>
    public static bool IsUnknown(ConstraintInfo constraint) => constraint.IsUnresolved || constraint.Condition is { Length: >= OracleSession.LongFetchSize };

    private static string List(IReadOnlyList<string> names) => string.Join(", ", names);

    private static string Referenced(TableRef? table, string owner) =>
        table is null ? "?" : table.Owner == owner ? table.Name : $"{table.Owner}.{table.Name}";
}
