using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Compare;

/// <summary>
/// The structure of one schema as read for a comparison (WP-20): every table, view and materialized view with its
/// columns, constraints and indexes, read with a few dictionary queries for the whole schema. Comparing works only on
/// snapshots, so a snapshot could also come from a file later ("Prod before the release").
/// </summary>
/// <param name="Owner">The schema, exactly as in the dictionary (<c>ERP</c>).</param>
/// <param name="ReadAt">When the dictionary was read.</param>
/// <param name="Objects">Tables, views and materialized views of the schema, by name (ordinal).</param>
public sealed record SchemaSnapshot(string Owner, DateTimeOffset ReadAt, IReadOnlyList<ObjectSnapshot> Objects)
{
    /// <summary>
    /// Read by a user who is not the owner and may not read every table: an object that is not here may exist all the same
    /// (review 3.83.0 schema-compare-audit, A13).
    /// </summary>
    public bool Partial { get; init; }
}

/// <summary>A table, view or materialized view of a <see cref="SchemaSnapshot"/>.</summary>
/// <param name="Name">Exact name as in the dictionary.</param>
/// <param name="Columns">The columns with the <c>INVISIBLE</c> ones (WP-119), in the order <see cref="ISchemaReader.GetDetailsAsync"/> reads them.</param>
/// <param name="Constraints">
/// Primary key, unique, foreign key and check constraints as <see cref="ISchemaReader.GetConstraintsAsync"/> reads them,
/// without the generated NOT NULL checks their column says already (<see cref="IsColumnNotNull"/>).
/// Views: only <c>WITH READ ONLY</c> and <c>WITH CHECK OPTION</c> (<see cref="ConstraintType.ViewReadOnly"/>,
/// <see cref="ConstraintType.ViewCheckOption"/>; WP-82), which are not in the view's text.
/// </param>
/// <param name="Indexes">Indexes as <see cref="ISchemaReader.GetIndexesAsync"/> reads them (without LOB indexes). Views: none.</param>
/// <param name="Comment">
/// The object's comment as <see cref="ISchemaReader.GetObjectInfoAsync"/> reads it (a materialized view's from
/// <c>ALL_MVIEW_COMMENTS</c>); null for none. Not compared – the DDL proposal writes it for an object it creates.
/// </param>
/// <param name="Definition">
/// Views and materialized views: the query as Oracle keeps it (<c>ALL_VIEWS.TEXT</c>, <c>ALL_MVIEWS.QUERY</c>), trimmed
/// as <see cref="ISchemaReader.GetDetailsAsync"/> reads it; null for tables (WP-82).
/// </param>
/// <param name="DefinitionTruncated">The definition reached the LONG fetch limit (32 767 characters) and may be cut off.</param>
/// <param name="Invalid"><c>ALL_OBJECTS.STATUS = 'INVALID'</c> (<see cref="TableSummary.IsInvalid"/>): a view's columns then have the type <c>UNDEFINED</c>.</param>
/// <param name="MView">Refresh and build options of a materialized view; null for tables and views.</param>
/// <param name="DependsOn">
/// Views and materialized views of the same schema this view or materialized view selects from (<c>ALL_DEPENDENCIES</c>),
/// for the order of a script; null for none.
/// </param>
public sealed record ObjectSnapshot(
    string Name,
    TableKind Kind,
    IReadOnlyList<ColumnInfo> Columns,
    IReadOnlyList<ConstraintInfo> Constraints,
    IReadOnlyList<IndexInfo> Indexes,
    bool IsIndexOrganized = false,
    bool Temporary = false,
    bool Partitioned = false,
    string? Comment = null,
    string? Definition = null,
    bool DefinitionTruncated = false,
    bool Invalid = false,
    MViewOptions? MView = null,
    IReadOnlyList<string>? DependsOn = null)
{
    /// <summary>An external table (<c>ORGANIZATION EXTERNAL</c>): its rows are files of the server.</summary>
    public bool External { get; init; }

    /// <summary>
    /// The check only says what the column says already. Not so for <c>NOT NULL ENABLE NOVALIDATE</c> and an unnamed
    /// <c>CHECK (X IS NOT NULL)</c>: the dictionary calls the column nullable, and the rule was nowhere to be seen (measured
    /// against Oracle 23; review 3.83.0 schema-compare-audit, A14).
    /// </summary>
    public bool IsColumnNotNull(ConstraintInfo constraint) =>
        constraint.IsColumnNotNull && !Columns.Any(c => c.Nullable && c.Name == constraint.NotNullColumn);

    /// <summary><c>WITH READ ONLY</c> or <c>WITH CHECK OPTION</c> of a view; <see cref="ViewOption.None"/> otherwise.</summary>
    public ViewOption ViewOption =>
        Kind != TableKind.View ? ViewOption.None
        : Constraints.Any(c => c.Type == ConstraintType.ViewReadOnly) ? ViewOption.ReadOnly
        : Constraints.Any(c => c.Type == ConstraintType.ViewCheckOption) ? ViewOption.CheckOption
        : ViewOption.None;

    /// <summary>
    /// What the query does not show: <c>WITH READ ONLY</c>/<c>WITH CHECK OPTION</c> of a view, a materialized view's
    /// <c>REFRESH FORCE ON DEMAND · ENABLE QUERY REWRITE</c>; null for none. The comparison and the definition dialog alike.
    /// </summary>
    public string? Options =>
        MView is { } mview ? mview.RefreshClause + (mview.QueryRewrite ? " · ENABLE QUERY REWRITE" : "")
        : ViewOption switch
        {
            ViewOption.ReadOnly => "WITH READ ONLY",
            ViewOption.CheckOption => "WITH CHECK OPTION",
            _ => null,
        };
}
