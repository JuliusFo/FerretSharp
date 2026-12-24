using FerretSharp.Core.Compare;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Compare;

/// <summary>
/// Snapshots and comparisons for the DDL tests, compared by the real <see cref="SchemaDiff"/>: a small copy of it paired keys by
/// name and counted comments, so the tests checked a matrix nobody gets (review 3.83.0 schema-compare-audit, C7). Also linked into
/// the integration tests.
/// </summary>
public static class TestComparison
{
    public static SchemaComparison Of(params SchemaSnapshot[] sides) => Of(new CompareOptions(Reference: 0), sides);

    public static SchemaComparison Of(CompareOptions options, params SchemaSnapshot[] sides) => SchemaDiff.Compare(sides, options);

    // ---- snapshot builders ----

    public static SchemaSnapshot Snapshot(string owner, params ObjectSnapshot[] objects) =>
        new(owner, DateTimeOffset.UnixEpoch, objects.OrderBy(o => o.Name, StringComparer.Ordinal).ToList());

    public static ObjectSnapshot Table(
        string name,
        IEnumerable<ColumnInfo> columns,
        IEnumerable<ConstraintInfo>? constraints = null,
        IEnumerable<IndexInfo>? indexes = null,
        TableKind kind = TableKind.Table,
        bool iot = false,
        bool temporary = false,
        bool partitioned = false,
        string? comment = null) =>
        new(name, kind, columns.Select((c, i) => c with { Position = i + 1 }).ToList(), constraints?.ToList() ?? [], indexes?.ToList() ?? [], iot, temporary, partitioned, comment);

    public static ColumnInfo Column(
        string name,
        string type,
        int? length = null,
        bool charSemantics = false,
        int? precision = null,
        int? scale = null,
        bool nullable = true,
        string? @default = null,
        bool identity = false,
        bool isVirtual = false,
        bool defaultOnNull = false,
        string? comment = null,
        bool always = false) =>
        new(name, type, length, charSemantics, precision, scale, nullable && !identity && !defaultOnNull, identity, @default, 0, comment, isVirtual, defaultOnNull, always);

    public static ConstraintInfo PrimaryKey(string name, params string[] columns) =>
        new(name, ConstraintType.PrimaryKey, columns, null, null, [], null, true, true, false, false, Generated(name));

    public static ConstraintInfo Unique(string name, params string[] columns) =>
        new(name, ConstraintType.Unique, columns, null, null, [], null, true, true, false, false, Generated(name));

    public static ConstraintInfo Check(string name, string condition, bool enabled = true) =>
        new(name, ConstraintType.Check, [], condition, null, [], null, enabled, enabled, false, false, Generated(name));

    public static ConstraintInfo ForeignKey(string name, string[] columns, TableRef references, string[] referencedColumns, string deleteRule = "NO ACTION", bool deferred = false) =>
        new(name, ConstraintType.ForeignKey, columns, null, references, referencedColumns, deleteRule, true, true, deferred, deferred, Generated(name));

    public static IndexInfo Index(string owner, string name, params IndexColumn[] columns) =>
        new(owner, name, columns.Any(c => c.IsExpression) ? "FUNCTION-BASED NORMAL" : "NORMAL", false, "VALID", columns, "USERS", false, true);

    public static IndexInfo UniqueIndex(string owner, string name, params IndexColumn[] columns) => Index(owner, name, columns) with { Unique = true };

    public static IndexColumn On(string column, bool descending = false) => new(column, false, descending);

    public static IndexColumn Expression(string expression, bool descending = false) => new(expression, true, descending);

    private static bool Generated(string name) => name.StartsWith("SYS_C", StringComparison.Ordinal);
}
