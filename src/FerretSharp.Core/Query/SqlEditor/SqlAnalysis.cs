using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Query;

/// <summary>A table (or view, synonym) a statement names, in dictionary form (<c>kunden</c> → <c>KUNDEN</c>).</summary>
/// <param name="Depth">Parenthesis depth: 0 for the statement's own FROM/JOIN, more inside subqueries.</param>
public sealed record SqlTableReference(string? Owner, string Name, string? Alias, int Depth)
{
    /// <summary>
    /// The database link of <c>tabelle@link</c>; null for a local table. The table is another database's: it never resolves
    /// against this connection's schema (review 3.40.0, A23).
    /// </summary>
    public string? DbLink { get; init; }
}

/// <summary>A table reference with the tokens of its name, owner and alias, as written (WP-108).</summary>
internal sealed record SqlTableUse(SqlTableReference Reference, SqlToken Name, SqlToken? Owner, SqlToken? Alias);

/// <summary>A bind variable compared with a column (<c>k.KUNDE_ID = :id</c>): the column suggests its type.</summary>
/// <param name="Qualifier">Alias or table before the column (<c>k</c>), in dictionary form; null without one.</param>
public sealed record SqlBindUse(string Bind, string? Qualifier, string Column);

/// <summary>What a statement is, as far as FerretSharp needs to know – not a SQL parser.</summary>
/// <param name="Binds">Bind variable names in order of first use, without duplicates (Oracle compares them case-insensitively).</param>
/// <param name="HasWhere">An UPDATE or DELETE with its own WHERE (not only one inside a subquery).</param>
/// <param name="ForUpdate">A query with FOR UPDATE (locks rows).</param>
public sealed record SqlStatementInfo(
    SqlStatementKind Kind,
    string FirstWord,
    IReadOnlyList<string> Binds,
    bool HasWhere,
    bool ForUpdate,
    IReadOnlyList<SqlTableReference> Tables,
    IReadOnlyList<SqlBindUse> BindUses)
{
    /// <summary>
    /// Aliases of subqueries in FROM, JOIN and APPLY (<c>(SELECT …) x</c>, <c>CROSS APPLY (SELECT …) "t"</c>) in dictionary
    /// form: row sources that are no table (WP-48).
    /// </summary>
    public IReadOnlyList<string> InlineViews { get; init; } = [];

    /// <summary>
    /// A statement without <c>;</c> before a <c>BEGIN</c>/<c>DECLARE</c> block: the splitter keeps both up to the
    /// <c>/</c> line rather than cut the block's body into statements of their own (<see cref="SqlSplitter.Split"/>).
    /// </summary>
    public bool RunsIntoBlock { get; init; }

    /// <summary>
    /// A PL/SQL block: the first statement in it that would end the workspace's transaction (WP-94, <see cref="SqlPlSql"/>);
    /// null if there is none.
    /// </summary>
    public SqlBlockProblem? BlockProblem { get; init; }

    public bool IsQuery => Kind == SqlStatementKind.Query && !ForUpdate;

    /// <summary>
    /// A PL/SQL block (<c>BEGIN</c>/<c>DECLARE</c>) or a <c>CALL</c>: runs in the workspace's transaction behind a savepoint
    /// (WP-94, ADR 0053). <c>EXEC</c> is SQL*Plus and is not run.
    /// </summary>
    public bool IsPlSql => Kind == SqlStatementKind.PlSql || (Kind == SqlStatementKind.Call && FirstWord == "CALL");

    /// <summary>Changes data in the workspace's transaction: DML or PL/SQL (asked before on Prod, never before DDL in a script).</summary>
    public bool Writes => IsDml || IsPlSql;

    public bool IsDml => Kind is SqlStatementKind.Insert or SqlStatementKind.Update or SqlStatementKind.Delete or SqlStatementKind.Merge;

    /// <summary>DDL the SQL editor runs (WP-22), a trigger too (WP-26) – it commits implicitly and cannot be undone.</summary>
    public bool IsDdl => Kind is SqlStatementKind.Ddl or SqlStatementKind.Trigger;

    /// <summary>An UPDATE or DELETE without WHERE changes every row of the table.</summary>
    public bool AffectsAllRows => Kind is SqlStatementKind.Update or SqlStatementKind.Delete && !HasWhere;

    /// <summary>Why the SQL editor does not run the statement (for the user); null if it does.</summary>
    public string? Rejection => Kind switch
    {
        _ when RunsIntoBlock => QueryText.SqlRejectRunsIntoBlock,
        SqlStatementKind.Query when ForUpdate => QueryText.SqlRejectForUpdate,
        SqlStatementKind.Query or SqlStatementKind.Insert or SqlStatementKind.Update or SqlStatementKind.Delete or SqlStatementKind.Merge => null,
        SqlStatementKind.Empty => QueryText.SqlRejectEmpty,
        SqlStatementKind.Ddl when Binds.Count > 0 => TextFormat.Format(QueryText.SqlRejectDdlBinds, Binds[0]),
        SqlStatementKind.Ddl or SqlStatementKind.Trigger => null,
        SqlStatementKind.Truncate when FirstWord == "TRUNCATE" => QueryText.SqlRejectTruncate,
        SqlStatementKind.Truncate => QueryText.SqlRejectDataLoss,
        SqlStatementKind.PlSqlObject => QueryText.SqlRejectPlSqlObject,
        SqlStatementKind.SystemTrigger => QueryText.SqlRejectSystemTrigger,
        SqlStatementKind.PlSql when BlockProblem is { ClosingCommit: true } => QueryText.SqlRejectClosingCommit,
        SqlStatementKind.PlSql when BlockProblem is { Word: SqlPlSql.AutonomousTransaction } => QueryText.SqlRejectAutonomousBlock,
        SqlStatementKind.PlSql when BlockProblem is { } problem => TextFormat.Format(QueryText.SqlRejectBlockEndsTransaction, problem.Word),
        SqlStatementKind.PlSql => null,
        SqlStatementKind.Call when FirstWord == "CALL" => null,
        SqlStatementKind.Call => TextFormat.Format(QueryText.SqlRejectExec, FirstWord),
        SqlStatementKind.TransactionControl => TextFormat.Format(QueryText.SqlRejectTransactionControl, FirstWord),
        SqlStatementKind.SessionControl => QueryText.SqlRejectSessionControl,
        SqlStatementKind.Lock => QueryText.SqlRejectLock,
        SqlStatementKind.Explain => QueryText.SqlRejectExplain,
        _ => TextFormat.Format(QueryText.SqlRejectOther, FirstWord),
    };
}

/// <summary>
/// What a statement does, as far as FerretSharp needs to know (part of <see cref="SqlScript"/> since R4b): its kind, binds,
/// WHERE, FOR UPDATE, the tables it names and the columns binds are compared with; the table a DDL statement changes; why
/// the schema path would refuse a statement. Deliberately not a parser.
/// </summary>
public static class SqlAnalysis
{
    /// <summary>Words that end a table reference instead of being its alias.</summary>
    private static readonly HashSet<string> NotAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "ON", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "CROSS", "OUTER", "NATURAL", "GROUP", "ORDER", "HAVING", "CONNECT",
        "START", "UNION", "INTERSECT", "MINUS", "EXCEPT", "FETCH", "OFFSET", "FOR", "SET", "USING", "VALUES", "RETURNING", "RETURN",
        "WHEN", "LOG", "PARTITION", "SAMPLE", "PIVOT", "UNPIVOT", "MODEL", "WINDOW", "LATERAL", "SELECT", "WITH", "AS", "LIMIT",
        "APPLY",
    };

    /// <summary>Words that end the table list of a FROM.</summary>
    private static readonly HashSet<string> FromListEnd = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "GROUP", "ORDER", "HAVING", "CONNECT", "START", "UNION", "INTERSECT", "MINUS", "EXCEPT", "FETCH", "OFFSET", "FOR",
        "MODEL", "WINDOW", "SET", "RETURNING", "LOG", "VALUES", "WHEN", "SELECT",
    };

    private static readonly HashSet<string> ComparisonOperators = new(StringComparer.OrdinalIgnoreCase)
    {
        "=", "<>", "!=", "^=", "<", ">", "<=", ">=", "LIKE",
    };

    /// <summary>
    /// Functions that keep a text a text of its character set (<c>UPPER(col) LIKE UPPER(:b)</c>, as the filter writes it): a
    /// bind or column inside one is still compared with the column (review 3.76.0 structure, A3).
    /// </summary>
    private static readonly HashSet<string> TextFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "UPPER", "LOWER", "TRIM", "LTRIM", "RTRIM",
    };

    /// <summary>
    /// Why the schema path (WP-22) would refuse <paramref name="statement"/>, for the user; null if it takes it. Lets a caller
    /// with several statements check all of them before the first runs – each DDL commits at once (R4a).
    /// </summary>
    public static string? DdlRejection(string statement)
    {
        if (SqlSplitter.Split(statement) is not [_])
        {
            return QueryText.SqlRejectNotSingle;
        }

        var info = Analyze(statement);
        return info.Rejection ?? (info.IsDdl ? null : TextFormat.Format(QueryText.SqlRejectNotDdl, info.FirstWord));
    }

    public static SqlStatementInfo Analyze(string statement)
    {
        var tokens = SqlTokenizer.Significant(statement);
        if (tokens.Count == 0)
        {
            return new SqlStatementInfo(SqlStatementKind.Empty, "", [], false, false, [], []);
        }

        var first = SqlClassifier.FirstWordOf(tokens);
        var kind = SqlClassifier.KindOf(tokens);
        var binds = new List<string>();
        var seenBinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // a List search made 65,000 binds quadratic (review WP-76)
        var hasWhere = false;
        var forUpdate = false;
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.IsSymbol("("))
            {
                depth++;
            }
            else if (token.IsSymbol(")"))
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (token.Kind == SqlTokenKind.Bind)
            {
                if (seenBinds.Add(token.Value))
                {
                    binds.Add(token.Value);
                }
            }
            else if (token.IsWord("WHERE") && depth == 0)
            {
                hasWhere = true;
            }
            else if (token.IsWord("FOR") && i + 1 < tokens.Count && tokens[i + 1].IsWord("UPDATE"))
            {
                forUpdate = true;
            }
        }

        // In a trigger ":new.x", ":old.x" (and the names of its REFERENCING clause) are its rows, not values to ask for.
        var (tables, inlineViews, _) = TablesOf(tokens);
        var runsIntoBlock = kind is not (SqlStatementKind.Trigger or SqlStatementKind.SystemTrigger or SqlStatementKind.PlSqlObject or SqlStatementKind.PlSql)
            && tokens.SkipLast(1).Any(t => t.IsSymbol(";"));
        return kind is SqlStatementKind.Trigger or SqlStatementKind.SystemTrigger
            ? new SqlStatementInfo(kind, first, [], hasWhere, forUpdate, tables, []) { InlineViews = inlineViews }
            : new SqlStatementInfo(kind, first, binds, hasWhere, forUpdate, tables, BindUsesOf(tokens))
            {
                InlineViews = inlineViews,
                RunsIntoBlock = runsIntoBlock,
                BlockProblem = kind == SqlStatementKind.PlSql ? SqlPlSql.ProblemOf(tokens) : null,
            };
    }

    /// <summary>
    /// The table a DDL statement changes (WP-22): <c>ALTER TABLE x</c>, <c>DROP TABLE x</c>, <c>TRUNCATE TABLE x</c>,
    /// <c>FLASHBACK TABLE x</c>, <c>RENAME x TO …</c>, <c>CREATE [UNIQUE | BITMAP] INDEX i ON x</c>, <c>COMMENT ON TABLE x</c>,
    /// <c>COMMENT ON COLUMN [owner.]x.c</c> – in dictionary form; null for anything else (a new table, a view, GRANT …).
    /// </summary>
    public static SqlTableReference? DdlTableOf(string statement)
    {
        var tokens = SqlTokenizer.Significant(statement);
        if (tokens.Count < 2 || SqlClassifier.KindOf(tokens) is not (SqlStatementKind.Ddl or SqlStatementKind.Truncate))
        {
            return null;
        }

        var first = SqlClassifier.FirstWordOf(tokens);
        if (first == "COMMENT" && tokens.Count > 3 && tokens[1].IsWord("ON") && tokens[2].IsWord("COLUMN"))
        {
            return ColumnTable(tokens);
        }

        int? at = first switch
        {
            "ALTER" or "DROP" or "TRUNCATE" or "FLASHBACK" when tokens[1].IsWord("TABLE") => 2,
            "RENAME" => 1,
            "CREATE" => IndexOn(tokens),
            "COMMENT" when tokens.Count > 3 && tokens[1].IsWord("ON") && tokens[2].IsWord("TABLE") => 3,
            _ => null,
        };

        return at is { } i ? DdlTargetAt(tokens, i) : null;
    }

    /// <summary>
    /// The index of <c>ALTER INDEX [owner.]i … ONLINE</c> (review 3.70.0, A17): an online rebuild waits for every open
    /// transaction on its table, so the schema path takes that table first; null for anything else.
    /// </summary>
    public static SqlTableReference? OnlineIndexOf(string statement)
    {
        var tokens = SqlTokenizer.Significant(statement);
        return tokens.Count > 2 && SqlClassifier.KindOf(tokens) == SqlStatementKind.Ddl && tokens[0].IsWord("ALTER") && tokens[1].IsWord("INDEX")
            && tokens.Any(t => t.IsWord("ONLINE"))
                ? DdlTargetAt(tokens, 2)
                : null;
    }

    /// <summary>
    /// The object a DDL statement names at <paramref name="i"/>: <c>[IF [NOT] EXISTS] [owner.]name</c>. Unlike a table in a
    /// query, a DDL target has no alias – every word is a name here (R4a: <c>ALTER TABLE log …</c> was not recognised, the
    /// table not taken first, and the ALTER could wait without a way to cancel it).
    /// </summary>
    private static SqlTableReference? DdlTargetAt(List<SqlToken> tokens, int i)
    {
        if (i + 1 < tokens.Count && tokens[i].IsWord("IF"))
        {
            i += tokens[i + 1].IsWord("EXISTS") ? 2 : tokens[i + 1].IsWord("NOT") && i + 2 < tokens.Count && tokens[i + 2].IsWord("EXISTS") ? 3 : 0;
        }

        if (DdlName(tokens, i) is not { } first)
        {
            return null;
        }

        return i + 2 < tokens.Count && tokens[i + 1].IsSymbol(".") && DdlName(tokens, i + 2) is { } second
            ? new SqlTableReference(first, second, null, 0)
            : new SqlTableReference(null, first, null, 0);
    }

    /// <summary>A name in dictionary form, keywords included (see <see cref="DdlTargetAt"/>); null for anything else.</summary>
    private static string? DdlName(List<SqlToken> tokens, int i) =>
        i < tokens.Count && tokens[i].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier ? Normalize(tokens[i]) : null;

    /// <summary><c>CREATE [UNIQUE | BITMAP | MULTIVALUE] INDEX [IF NOT EXISTS] name ON x</c>: the position of x.</summary>
    private static int? IndexOn(List<SqlToken> tokens)
    {
        var index = tokens.FindIndex(t => t.IsWord("INDEX"));
        if (index is < 1 or > 2 || tokens.Take(index).Skip(1).Any(t => !(t.IsWord("UNIQUE") || t.IsWord("BITMAP") || t.IsWord("MULTIVALUE"))))
        {
            return null;
        }

        var on = tokens.FindIndex(index, t => t.IsWord("ON"));
        return on > 0 ? on + 1 : null;
    }

    /// <summary><c>COMMENT ON COLUMN owner.table.column</c> or <c>table.column</c>: the table, with its owner if given.</summary>
    private static SqlTableReference? ColumnTable(List<SqlToken> tokens)
    {
        // owner . table . column IS '…' – names separated by dots up to IS
        var parts = new List<string>();
        for (var i = 3; i < tokens.Count; i += 2)
        {
            if (DdlName(tokens, i) is not { } name)
            {
                return null;
            }

            parts.Add(name);
            if (i + 1 >= tokens.Count || tokens[i + 1].IsWord("IS"))
            {
                break;
            }

            if (!tokens[i + 1].IsSymbol("."))
            {
                return null;
            }
        }

        return parts switch
        {
            [var owner, var table, _] => new SqlTableReference(owner, table, null, 0),
            [var table, _] => new SqlTableReference(null, table, null, 0),
            _ => null,
        };
    }

    /// <summary>
    /// The tables a statement names with the tokens they are written with (WP-108: hover, markers): <paramref name="tokens"/>
    /// are the significant ones (<see cref="SqlTokenizer.Significant"/>). With the aliases of its inline views, from the same
    /// pass (review WP-108, 2: the markers run after every pause in typing).
    /// </summary>
    internal static (List<SqlTableUse> Uses, List<string> InlineViews) TableUsesOf(List<SqlToken> tokens)
    {
        var (_, inlineViews, uses) = TablesOf(tokens);
        return (uses, inlineViews);
    }

    /// <summary>
    /// The names of the statement's common table expressions in dictionary form (<c>WITH offen AS (…), alt (a, b) AS (…)</c>):
    /// row sources that are no table (WP-108). Also in a subquery's own WITH.
    /// </summary>
    internal static HashSet<string> CteNamesOf(List<SqlToken> tokens)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < tokens.Count; i++)
        {
            if (!tokens[i].IsWord("WITH"))
            {
                continue;
            }

            var next = i + 1;
            while (CteAt(tokens, next) is { } cte)
            {
                names.Add(cte.Name);
                next = CloseOf(tokens, cte.Body) + 1;
                if (next >= tokens.Count || !tokens[next].IsSymbol(","))
                {
                    break;
                }

                next++;
            }
        }

        return names;
    }

    /// <summary><c>name [(columns)] AS (</c> at <paramref name="i"/>: the name and the index of the body's parenthesis.</summary>
    private static (string Name, int Body)? CteAt(List<SqlToken> tokens, int i)
    {
        if (Name(tokens, i) is not { } name)
        {
            return null;
        }

        var next = i + 1;
        if (next < tokens.Count && tokens[next].IsSymbol("("))
        {
            next = CloseOf(tokens, next) + 1;
        }

        return next + 1 < tokens.Count && tokens[next].IsWord("AS") && tokens[next + 1].IsSymbol("(") ? (name, next + 1) : null;
    }

    /// <summary>The index of the parenthesis closing the one at <paramref name="open"/>; the last token if it is never closed.</summary>
    private static int CloseOf(List<SqlToken> tokens, int open)
    {
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            if (tokens[i].IsSymbol("("))
            {
                depth++;
            }
            else if (tokens[i].IsSymbol(")") && --depth == 0)
            {
                return i;
            }
        }

        return tokens.Count - 1;
    }

    /// <summary>
    /// Tables after FROM (and the commas of its list), JOIN, INTO, USING and a leading UPDATE, with their aliases. Subqueries
    /// in FROM are skipped as tables; their own FROM counts at a deeper level, their alias is an inline view. The FROM of
    /// <c>EXTRACT(YEAR FROM d)</c> and <c>TRIM(LEADING '0' FROM n)</c> names a value, not a table (review WP-108, 1).
    /// </summary>
    private static (List<SqlTableReference> Tables, List<string> InlineViews, List<SqlTableUse> Uses) TablesOf(List<SqlToken> tokens)
    {
        var tables = new List<SqlTableReference>();
        var uses = new List<SqlTableUse>();
        var inlineViews = new List<string>();
        var depth = 0;
        var fromListDepth = new HashSet<int>();
        var opened = new Stack<bool>(); // per open parenthesis: a subquery standing as a row source
        var valueFrom = new Stack<bool>(); // per open parenthesis: EXTRACT or TRIM, whose FROM takes a value
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.IsSymbol("("))
            {
                opened.Push(StartsInlineView(tokens, i, fromListDepth.Contains(depth)));
                valueFrom.Push(i > 0 && (tokens[i - 1].IsWord("EXTRACT") || tokens[i - 1].IsWord("TRIM")));
                depth++;
                continue;
            }

            if (token.IsSymbol(")"))
            {
                fromListDepth.Remove(depth);
                depth = Math.Max(0, depth - 1);
                valueFrom.TryPop(out _);
                if (opened.TryPop(out var inlineView) && inlineView && AliasAt(tokens, i + 1) is { } alias)
                {
                    inlineViews.Add(alias);
                }

                continue;
            }

            if (token.Kind == SqlTokenKind.Word && FromListEnd.Contains(token.Value))
            {
                fromListDepth.Remove(depth);
            }

            if (token.IsWord("FROM") && valueFrom.TryPeek(out var ofValue) && ofValue)
            {
                continue;
            }

            var startsReference = token.IsWord("FROM") || token.IsWord("JOIN") || token.IsWord("INTO") || token.IsWord("USING")
                                  || (i == 0 && token.IsWord("UPDATE"))
                                  || (token.IsSymbol(",") && fromListDepth.Contains(depth));
            if (!startsReference)
            {
                continue;
            }

            if (token.IsWord("FROM"))
            {
                fromListDepth.Add(depth);
            }

            if (ReferenceAt(tokens, i + 1, depth) is { } reference)
            {
                tables.Add(reference.Table);
                uses.Add(new SqlTableUse(reference.Table, tokens[reference.NameAt], reference.OwnerAt is { } o ? tokens[o] : null,
                    reference.AliasAt is { } a ? tokens[a] : null));
                i = reference.Next - 1;
            }
        }

        return (tables, inlineViews, uses);
    }

    /// <summary>
    /// The parenthesis at <paramref name="i"/> opens a query that stands as a row source: after FROM, JOIN, APPLY, LATERAL or a
    /// comma of a FROM list (<paramref name="inFromList"/>).
    /// </summary>
    private static bool StartsInlineView(List<SqlToken> tokens, int i, bool inFromList) =>
        i > 0 && i + 1 < tokens.Count && (tokens[i + 1].IsWord("SELECT") || tokens[i + 1].IsWord("WITH"))
        && (tokens[i - 1].IsWord("FROM") || tokens[i - 1].IsWord("JOIN") || tokens[i - 1].IsWord("APPLY") || tokens[i - 1].IsWord("LATERAL")
            || (tokens[i - 1].IsSymbol(",") && inFromList));

    /// <summary>The alias at <paramref name="i"/> (after an optional AS) in dictionary form; null if there is none.</summary>
    private static string? AliasAt(List<SqlToken> tokens, int i)
    {
        if (i < tokens.Count && tokens[i].IsWord("AS"))
        {
            i++;
        }

        return Name(tokens, i);
    }

    private static (SqlTableReference Table, int Next, int NameAt, int? OwnerAt, int? AliasAt)? ReferenceAt(List<SqlToken> tokens, int i, int depth)
    {
        if (Name(tokens, i) is not { } first)
        {
            return null; // a subquery, or no name at all
        }

        string? owner = null;
        int? ownerAt = null;
        var name = first;
        var nameAt = i;
        var next = i + 1;
        if (next + 1 < tokens.Count && tokens[next].IsSymbol(".") && Name(tokens, next + 1) is { } second)
        {
            owner = first;
            ownerAt = i;
            name = second;
            nameAt = next + 1;
            next += 2;
        }

        string? link = null;
        if (next < tokens.Count && tokens[next].IsSymbol("@"))
        {
            // A database link: @name, also @name.domain.
            link = next + 1 < tokens.Count ? tokens[next + 1].Value : "";
            next += 2;
            while (next + 1 < tokens.Count && tokens[next].IsSymbol(".") && Name(tokens, next + 1) is { } part)
            {
                link += "." + part;
                next += 2;
            }
        }

        if (next < tokens.Count && tokens[next].IsWord("AS") && !(next + 1 < tokens.Count && tokens[next + 1].IsWord("OF")))
        {
            next++;
        }

        string? alias = null;
        int? aliasAt = null;
        if (next < tokens.Count && (tokens[next].Kind == SqlTokenKind.QuotedIdentifier
                                    || (tokens[next].Kind == SqlTokenKind.Word && !NotAliases.Contains(tokens[next].Value))))
        {
            alias = Normalize(tokens[next]);
            aliasAt = next;
            next++;
        }

        return (new SqlTableReference(owner, name, alias, depth) { DbLink = link }, next, nameAt, ownerAt, aliasAt);
    }

    /// <summary>
    /// Binds compared with a column: <c>col = :b</c>, <c>:b = t.col</c>, <c>col BETWEEN :a AND :b</c>, <c>col IN (:a, :b)</c>,
    /// also inside text functions (<c>UPPER(RTRIM(col)) LIKE UPPER(:b)</c>).
    /// </summary>
    private static List<SqlBindUse> BindUsesOf(List<SqlToken> tokens)
    {
        var uses = new List<SqlBindUse>();
        var lastInList = (Bind: -1, Column: ((string? Qualifier, string Column)?)null);
        for (var k = 0; k < tokens.Count; k++)
        {
            if (tokens[k].Kind != SqlTokenKind.Bind)
            {
                continue;
            }

            var bind = tokens[k].Value;
            (string? Qualifier, string Column)? column = null;
            var (left, right) = Unwrapped(tokens, k);
            if (left >= 1 && IsComparison(tokens[left]))
            {
                column = ColumnBefore(tokens, left - 1);
            }
            else if (right + 1 < tokens.Count && IsComparison(tokens[right]))
            {
                column = ColumnAfter(tokens, right + 1);
            }
            else if (k >= 2 && tokens[k - 1].IsWord("BETWEEN"))
            {
                column = ColumnBefore(tokens, k - 2);
            }
            else if (k >= 4 && tokens[k - 1].IsWord("AND") && tokens[k - 3].IsWord("BETWEEN"))
            {
                column = ColumnBefore(tokens, k - 4);
            }
            else if (InListColumn(tokens, k, lastInList) is { } inList)
            {
                column = inList;
                lastInList = (k, inList);
            }

            if (column is { } c)
            {
                uses.Add(new SqlBindUse(bind, c.Qualifier, c.Column));
            }
        }

        return uses;
    }

    /// <param name="last">The bind before in the same list, if it was one, and its column: the walk back stops there – walking
    /// the whole list for every bind made a list of 1,000 binds quadratic (review WP-76).</param>
    private static (string? Qualifier, string Column)? InListColumn(List<SqlToken> tokens, int k, (int Bind, (string? Qualifier, string Column)? Column) last)
    {
        var i = k - 1;
        while (i >= 0 && (tokens[i].IsSymbol(",") || tokens[i].Kind is SqlTokenKind.Bind or SqlTokenKind.Text or SqlTokenKind.Number))
        {
            if (i == last.Bind)
            {
                return last.Column;
            }

            i--;
        }

        return i >= 2 && tokens[i].IsSymbol("(") && tokens[i - 1].IsWord("IN") ? ColumnBefore(tokens, i - 2) : null;
    }

    /// <summary>The tokens left and right of the bind at <paramref name="k"/> outside the text functions around it (<c>UPPER(:b)</c>).</summary>
    private static (int Left, int Right) Unwrapped(List<SqlToken> tokens, int k)
    {
        var (left, right) = (k - 1, k + 1);
        while (left >= 1 && tokens[left].IsSymbol("(") && IsTextFunction(tokens[left - 1]) && right < tokens.Count && tokens[right].IsSymbol(")"))
        {
            (left, right) = (left - 2, right + 1);
        }

        return (left, right);
    }

    private static bool IsTextFunction(SqlToken token) => token.Kind == SqlTokenKind.Word && TextFunctions.Contains(token.Value);

    /// <summary>The column ending at <paramref name="i"/>, also inside text functions (<c>UPPER(RTRIM(k.col))</c>).</summary>
    private static (string? Qualifier, string Column)? ColumnBefore(List<SqlToken> tokens, int i)
    {
        var wraps = 0;
        while (i >= 0 && tokens[i].IsSymbol(")"))
        {
            (wraps, i) = (wraps + 1, i - 1);
        }

        if (i < 0 || Name(tokens, i) is not { } column)
        {
            return null;
        }

        var (qualifier, start) = i >= 2 && tokens[i - 1].IsSymbol(".") && Name(tokens, i - 2) is { } q ? (q, i - 2) : (null, i);
        for (; wraps > 0; wraps--, start -= 2)
        {
            if (start < 2 || !tokens[start - 1].IsSymbol("(") || !IsTextFunction(tokens[start - 2]))
            {
                return null;
            }
        }

        return (qualifier, column);
    }

    private static (string? Qualifier, string Column)? ColumnAfter(List<SqlToken> tokens, int i)
    {
        while (i + 1 < tokens.Count && IsTextFunction(tokens[i]) && tokens[i + 1].IsSymbol("("))
        {
            i += 2;
        }

        if (Name(tokens, i) is not { } first)
        {
            return null;
        }

        return i + 2 < tokens.Count && tokens[i + 1].IsSymbol(".") && Name(tokens, i + 2) is { } column ? (first, column) : (null, first);
    }

    private static bool IsComparison(SqlToken token) =>
        token.Kind is SqlTokenKind.Symbol or SqlTokenKind.Word && ComparisonOperators.Contains(token.Value);

    /// <summary>A name token in dictionary form; null for anything else (keywords that end a reference included).</summary>
    internal static string? NameAt(List<SqlToken> tokens, int i) => Name(tokens, i);

    private static string? Name(List<SqlToken> tokens, int i) =>
        i >= 0 && i < tokens.Count && tokens[i].Kind switch
        {
            SqlTokenKind.QuotedIdentifier => true,
            SqlTokenKind.Word => !NotAliases.Contains(tokens[i].Value),
            _ => false,
        }
            ? Normalize(tokens[i])
            : null;

    /// <summary>A name in dictionary form: quoted as written, unquoted in upper case.</summary>
    internal static string Normalize(SqlToken token) =>
        token.Kind == SqlTokenKind.QuotedIdentifier ? token.Value : token.Value.ToUpperInvariant();
}
