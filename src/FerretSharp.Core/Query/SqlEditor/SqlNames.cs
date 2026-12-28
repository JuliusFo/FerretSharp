using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>
/// What the SQL editor's hover, enum hints and name markers (WP-108) know of the schema: the cache, the presentation of a
/// table (C# names, enum members) and the entity of a table.
/// </summary>
/// <param name="Present">The presentation of a table; <see cref="TablePresentation.Plain"/> without a model.</param>
/// <param name="EntityOf">The entity name of a table; null without one.</param>
/// <param name="Mapping">The C# model, for the quick fix from an entity name to its table; null without one.</param>
/// <param name="Time">The clock of the time limit for reading table structures; null = the system's (tests set their own).</param>
public sealed record SqlSchemaContext(
    SchemaCache Schema, Func<TableDetails, TablePresentation> Present, Func<TableRef, string?> EntityOf, ClrModelMapping? Mapping,
    TimeProvider? Time = null);

/// <summary>
/// The names of one statement with their places (WP-108): the tables it names, their aliases, its common table expressions
/// and inline views, and how a name before a dot resolves. Built on <see cref="SqlTokenizer"/> and the table references of
/// <see cref="SqlAnalysis"/> – no parser: what it cannot tell, it leaves alone.
/// </summary>
internal sealed class SqlNames
{
    /// <summary>Words Oracle reads as values, not columns: never marked, never looked up.</summary>
    private static readonly HashSet<string> PseudoColumns = new(StringComparer.Ordinal)
    {
        "ROWID", "ROWNUM", "LEVEL", "NEXTVAL", "CURRVAL", "ORA_ROWSCN", "ORA_ARCHIVE_STATE", "COLUMN_VALUE", "OBJECT_VALUE", "OBJECT_ID", "SYSDATE",
        "SYSTIMESTAMP", "USER", "UID", "CURRENT_DATE", "CURRENT_TIMESTAMP", "LOCALTIMESTAMP", "DBTIMEZONE", "SESSIONTIMEZONE",
        "CONNECT_BY_ISLEAF", "CONNECT_BY_ISCYCLE", "NULL", "TRUE", "FALSE",
    };

    private readonly HashSet<string> _ctes;
    private readonly HashSet<string> _inlineViews;

    private SqlNames(string text, List<SqlToken> tokens, SqlStatementKind kind, List<SqlTableUse> tables, HashSet<string> ctes, HashSet<string> inlineViews)
    {
        Text = text;
        Tokens = tokens;
        Kind = kind;
        Tables = tables;
        _ctes = ctes;
        _inlineViews = inlineViews;
    }

    public string Text { get; }

    /// <summary>The significant tokens (no spaces, no comments); offsets are the statement's.</summary>
    public List<SqlToken> Tokens { get; }

    public SqlStatementKind Kind { get; }

    public List<SqlTableUse> Tables { get; }

    /// <summary>Queries and DML: the statements whose names are looked up. PL/SQL, DDL and the rest are left alone.</summary>
    public bool ChecksNames => Kind is SqlStatementKind.Query or SqlStatementKind.Insert or SqlStatementKind.Update
        or SqlStatementKind.Delete or SqlStatementKind.Merge;

    public static SqlNames Of(string statement)
    {
        var tokens = SqlTokenizer.Significant(statement);
        if (tokens.Count == 0)
        {
            return new SqlNames(statement, tokens, SqlStatementKind.Empty, [], [], []);
        }

        var kind = SqlClassifier.KindOf(tokens);
        var (uses, inlineViews) = SqlAnalysis.TableUsesOf(tokens);
        return new SqlNames(statement, tokens, kind, uses, SqlAnalysis.CteNamesOf(tokens), inlineViews.ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>The index of the token at <paramref name="offset"/>; -1 between tokens.</summary>
    public int IndexAt(int offset)
    {
        var (low, high) = (0, Tokens.Count - 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var token = Tokens[middle];
            if (offset < token.Start)
            {
                high = middle - 1;
            }
            else if (offset >= token.End)
            {
                low = middle + 1;
            }
            else
            {
                return middle;
            }
        }

        return -1;
    }

    /// <summary>The index of the token that starts where <paramref name="token"/> does; -1 if none does.</summary>
    public int IndexOf(SqlToken token) => IndexAt(token.Start) is var i and >= 0 && Tokens[i].Start == token.Start ? i : -1;

    /// <summary>The token at <paramref name="i"/> is a name: a word that is no clause keyword, or a quoted name.</summary>
    public string? NameAt(int i) => SqlAnalysis.NameAt(Tokens, i);

    public bool IsSymbol(int i, string symbol) => i >= 0 && i < Tokens.Count && Tokens[i].IsSymbol(symbol);

    /// <summary>A word Oracle reads as a value (<c>ROWID</c>, <c>NEXTVAL</c>, <c>SYSDATE</c>); quoted names never are.</summary>
    public bool IsPseudoColumn(int i) => Tokens[i].Kind == SqlTokenKind.Word && PseudoColumns.Contains(Tokens[i].Value.ToUpperInvariant());

    /// <summary>
    /// A quoted name with lower case letters (<c>"Kunden"</c>): the cache may not know it in this spelling – never marked
    /// unless the cache knows it.
    /// </summary>
    public bool IsQuotedLowercase(int i) => Tokens[i].Kind == SqlTokenKind.QuotedIdentifier && Tokens[i].Value.Any(char.IsLower);

    /// <summary>The table reference whose name, owner or alias is the token at <paramref name="i"/>; null if none.</summary>
    public SqlTableUse? UseAt(int i)
    {
        var start = Tokens[i].Start;
        return Tables.FirstOrDefault(t => t.Name.Start == start || t.Owner?.Start == start || t.Alias?.Start == start);
    }

    /// <summary>A table reference that stands for a table of this database: no common table expression, no database link.</summary>
    public bool IsLocalTable(SqlTableUse use) =>
        use.Reference.DbLink is null && !(use.Reference.Owner is null && _ctes.Contains(use.Reference.Name));

    /// <summary>
    /// The qualifier before the name at <paramref name="i"/>: <c>k</c> of <c>k.NAME</c>, owner and table of
    /// <c>APP.KUNDEN.NAME</c>; null without one.
    /// </summary>
    public (string? Owner, string Name)? QualifierOf(int i)
    {
        if (!IsSymbol(i - 1, ".") || NameAt(i - 2) is not { } qualifier)
        {
            return null;
        }

        return IsSymbol(i - 3, ".") && NameAt(i - 4) is { } owner ? (owner, qualifier) : (null, qualifier);
    }

    /// <summary>
    /// The table a qualifier stands for: the alias of a reference, else a reference without alias of that name (and owner).
    /// Null if it is none, a common table expression, an inline view, a database link, no table of the cache, or several
    /// different tables (the same alias in two subqueries).
    /// </summary>
    public TableSummary? TableOf((string? Owner, string Name) qualifier, SchemaCache schema)
    {
        if (qualifier.Owner is null && (_inlineViews.Contains(qualifier.Name) || _ctes.Contains(qualifier.Name)))
        {
            return null;
        }

        var uses = qualifier.Owner is null ? Tables.Where(t => t.Reference.Alias == qualifier.Name).ToList() : [];
        if (uses.Count == 0)
        {
            uses = Tables.Where(t => t.Reference.Alias is null && t.Reference.Name == qualifier.Name
                                     && (qualifier.Owner is null || (t.Reference.Owner ?? schema.Owner) == qualifier.Owner)).ToList();
        }

        if (uses.Count == 0 || !uses.All(IsLocalTable))
        {
            return null;
        }

        var tables = uses.Select(u => SqlCompletion.Resolve(schema, u.Reference)).DistinctBy(t => t?.Ref).ToList();
        return tables is [{ } only] ? only : null;
    }

    /// <summary>
    /// The statement has row sources whose columns are not known here: an inline view, a common table expression, a link. A column without a
    /// qualifier may be of one of those (deep review 3.84.0 sql-tools, A22).
    /// </summary>
    public bool HasOtherSources => _hasOtherSources ??= _inlineViews.Count > 0 || _ctes.Count > 0 || Tables.Any(t => !IsLocalTable(t))
        || Enumerable.Range(2, Math.Max(0, Tokens.Count - 2)).Any(i => Tokens[i].IsWord("SELECT") && Tokens[i - 1].IsSymbol("(") // an inline view without alias
            && (Tokens[i - 2].IsWord("FROM") || Tokens[i - 2].IsWord("JOIN") || Tokens[i - 2].IsWord("APPLY")));

    private bool? _hasOtherSources;

    /// <summary>
    /// The tables the query at token <paramref name="at"/> reads from, then those of the queries around it – the nearest first, as Oracle
    /// resolves a name there; only tables of the cache (deep review 3.84.0 sql-tools, A16).
    /// </summary>
    public IReadOnlyList<SqlTableUse> UsesFrom(int at)
    {
        if (Tokens.Count == 0)
        {
            return [];
        }

        var (scopes, parents, ofTables) = SqlAnalysis.ScopesOf(Tokens, Tables);
        var found = new List<SqlTableUse>();
        for (var scope = scopes[Math.Clamp(at, 0, Tokens.Count - 1)]; scope >= 0; scope = parents[scope])
        {
            found.AddRange(Tables.Where((_, t) => ofTables[t] == scope));

            // A later branch of a set operation: the first one has the number of the statement and stands beside it, not around. Within a
            // parenthesis the statement is around it all the same: EXISTS (… UNION ALL … WHERE r.x = k.|).
            if (parents[scope] >= 0 && parents[parents[scope]] < 0 && Array.IndexOf(scopes, scope) is > 0 and var select
                && (Tokens[select - 1].IsWord("UNION") || Tokens[select - 1].IsWord("ALL") || Tokens[select - 1].IsWord("MINUS")
                    || Tokens[select - 1].IsWord("INTERSECT") || Tokens[select - 1].IsWord("EXCEPT"))
                && Tokens.Take(select).Sum(t => t.IsSymbol("(") ? 1 : t.IsSymbol(")") ? -1 : 0) == 0)
            {
                break;
            }
        }

        return found;
    }

    /// <summary>The tables of the cache the statement reads from, each once (common table expressions and links left out).</summary>
    public List<TableSummary> LocalTables(SchemaCache schema) =>
        Tables.Where(IsLocalTable).Select(t => SqlCompletion.Resolve(schema, t.Reference)).OfType<TableSummary>().DistinctBy(t => t.Ref).ToList();

    /// <summary>
    /// The column a literal at <paramref name="k"/> is compared with: <c>col = 'O'</c>, <c>'O' = t.col</c> (also <c>&lt;&gt;</c>,
    /// <c>!=</c>, <c>^=</c>) and <c>col [NOT] IN ('O', 'G')</c>. The index of the column's token, or -1.
    /// </summary>
    /// <remarks>
    /// Of a list the answer is kept for the next literal: each walked back to the parenthesis, 20 000 values took 400 million steps after every
    /// pause in typing (deep review 3.84.0 sql-tools, A19).
    /// </remarks>
    public int ColumnComparedWith(int k)
    {
        if (k >= 2 && IsEquality(k - 1))
        {
            return ColumnEndingAt(k - 2);
        }

        if (IsEquality(k + 1))
        {
            return ColumnStartingAt(k + 2);
        }

        _listEnd = k < _listEnd ? 0 : _listEnd; // asked out of order
        var i = k - 1;
        while (i >= 0 && i >= _listEnd && (Tokens[i].IsSymbol(",") || Tokens[i].Kind is SqlTokenKind.Text or SqlTokenKind.Number))
        {
            i--;
        }

        if (i >= 0 && i == _listEnd - 1 && _listEnd > 0)
        {
            _listEnd = k + 1; // the same list, up to the literal before
            return _listColumn;
        }

        var column = i < 2 || !Tokens[i].IsSymbol("(") || !Tokens[i - 1].IsWord("IN") ? -1 : ColumnEndingAt(Tokens[i - 2].IsWord("NOT") ? i - 3 : i - 2);
        (_listEnd, _listColumn) = (k + 1, column);
        return column;
    }

    /// <summary>One behind the literal <see cref="ColumnComparedWith"/> was last asked for in a list, and its answer.</summary>
    private int _listEnd;
    private int _listColumn = -1;

    private bool IsEquality(int i) => i >= 0 && i < Tokens.Count && Tokens[i].Kind == SqlTokenKind.Symbol && Tokens[i].Value is "=" or "<>" or "!=" or "^=";

    private int ColumnEndingAt(int i) => i >= 0 && NameAt(i) is not null && !IsPseudoColumn(i) ? i : -1;

    private int ColumnStartingAt(int i)
    {
        if (NameAt(i) is null)
        {
            return -1;
        }

        // t.col or owner.t.col: the last name of the chain, never one before a parenthesis (a function).
        while (IsSymbol(i + 1, ".") && NameAt(i + 2) is not null)
        {
            i += 2;
        }

        return IsSymbol(i + 1, "(") || IsPseudoColumn(i) ? -1 : i;
    }

    /// <summary>
    /// The value a literal stands for: <c>'O''Neil'</c> → <c>O'Neil</c>, <c>N'x'</c> and <c>U'x'</c> → <c>x</c>, <c>q'[x]'</c> → <c>x</c>, a
    /// number as written. Null for a literal that is not closed, or has escapes (<c>U'\00e4'</c>).
    /// </summary>
    public static string? LiteralValue(SqlToken token)
    {
        if (token.Kind == SqlTokenKind.Number)
        {
            return token.Value;
        }

        var text = token.Value;
        if (text.Length > 0 && text[0] is 'n' or 'N' or 'u' or 'U')
        {
            if (text[0] is 'u' or 'U' && text.Contains('\\', StringComparison.Ordinal))
            {
                return null;
            }

            text = text[1..];
        }

        if (text.Length >= 5 && text[0] is 'q' or 'Q' && text[1] == '\'')
        {
            return text[^1] == '\'' ? text[3..^2] : null;
        }

        return text.Length >= 2 && text[0] is '\'' or '\u2019' && text[^1] == '\'' ? text[1..^1].Replace("''", "'", StringComparison.Ordinal) : null;
    }
}
