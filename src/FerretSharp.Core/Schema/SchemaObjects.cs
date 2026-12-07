namespace FerretSharp.Core.Schema;

/// <summary>
/// What kind of object the explorer lists (WP-91): a table, view or materialized view – one namespace in Oracle – or a
/// PL/SQL unit by its kind (a trigger has a namespace of its own). Stored as text: a new kind raises the version of
/// <see cref="FavoriteStore"/> and <see cref="Workspaces.RecentObjectStore"/> – an older FerretSharp reads an unknown text as a
/// broken file, not as an entry to leave out (only an unknown number is left out; review WP-91, 3).
/// </summary>
public enum SchemaObjectKind
{
    Table,
    Package,
    Procedure,
    Function,
    Trigger,
}

/// <summary>Kinds of the objects the explorer lists.</summary>
public static class SchemaObjects
{
    public static SchemaObjectKind KindOf(PlSqlKind kind) => kind switch
    {
        PlSqlKind.Package => SchemaObjectKind.Package,
        PlSqlKind.Procedure => SchemaObjectKind.Procedure,
        PlSqlKind.Function => SchemaObjectKind.Function,
        _ => SchemaObjectKind.Trigger,
    };

    /// <summary>The PL/SQL kind of <paramref name="kind"/>; null for a table.</summary>
    public static PlSqlKind? PlSqlKindOf(SchemaObjectKind kind) => kind switch
    {
        SchemaObjectKind.Package => PlSqlKind.Package,
        SchemaObjectKind.Procedure => PlSqlKind.Procedure,
        SchemaObjectKind.Function => PlSqlKind.Function,
        SchemaObjectKind.Trigger => PlSqlKind.Trigger,
        _ => null,
    };
}
