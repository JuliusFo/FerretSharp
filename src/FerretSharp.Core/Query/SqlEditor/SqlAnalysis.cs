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

/// <summary>
/// The queries of a statement, as numbers: 0 for the statement itself, another for each subquery, each SELECT of a set operation or
/// of an INSERT, and in a PL/SQL block for each of its statements. Not the depth of parentheses: <c>IN (:p)</c> and
/// <c>UPPER(:p)</c> are in the query around them (code review R17, 1).
/// </summary>
public sealed class SqlScopes
{
    public static readonly SqlScopes None = new([-1], []);

    private readonly IReadOnlyList<int> _parents;
    private readonly int[] _statements;
    private readonly ILookup<int, int> _tables;
    private readonly ILookup<int, int> _tablesOfStatements;

    /// <param name="parents">Per number the query around it, a smaller number; -1 for a statement.</param>
    /// <param name="ofTables">Per table of <see cref="SqlStatementInfo.Tables"/> the query that names it.</param>
    public SqlScopes(IReadOnlyList<int> parents, IReadOnlyList<int> ofTables)
    {
        ArgumentNullException.ThrowIfNull(parents);
        ArgumentNullException.ThrowIfNull(ofTables);
        _parents = parents;
        _statements = new int[parents.Count];
        for (var i = 0; i < parents.Count; i++)
        {
            _statements[i] = parents[i] < 0 ? i : _statements[parents[i]];
        }

        _tables = Enumerable.Range(0, ofTables.Count).ToLookup(t => ofTables[t]);
        _tablesOfStatements = Enumerable.Range(0, ofTables.Count).ToLookup(t => _statements[ofTables[t]]);
    }

    /// <summary>
    /// The tables a column in <paramref name="scope"/> may be of, nearest first: of that query, of the ones around it, then the rest
    /// of its statement – not those of the block's other statements, which are none of its business. Grouped once: a look at every
    /// table for each bind took seconds for a block of thousands of statements (code review R17, N1).
    /// </summary>
    public IEnumerable<int> TablesFrom(int scope)
    {
        var around = new HashSet<int>();
        foreach (var table in TablesAround(scope))
        {
            around.Add(table);
            yield return table;
        }

        foreach (var table in _tablesOfStatements[_statements[scope]].Where(t => !around.Contains(t)))
        {
            yield return table;
        }
    }

    /// <summary><see cref="TablesFrom"/> without the rest of the statement, which is the same for all its queries.</summary>
    internal IEnumerable<int> TablesAround(int scope)
    {
        for (var at = scope; at >= 0; at = _parents[at])
        {
            foreach (var table in _tables[at])
            {
                yield return table;
            }
        }
    }

    /// <summary>The number of the statement <paramref name="scope"/> is in.</summary>
    internal int StatementOf(int scope) => _statements[scope];
}

/// <summary>A bind variable compared with a column (<c>k.KUNDE_ID = :id</c>) or inserted into one: the column suggests its type.</summary>
/// <param name="Qualifier">Alias or table before the column (<c>k</c>), in dictionary form; null without one.</param>
public sealed record SqlBindUse(string Bind, string? Qualifier, string Column)
{
    /// <summary>The query the bind is in (<see cref="SqlScopes"/>): the nearest table that has the column is meant. 0 with a qualifier.</summary>
    public int Scope { get; init; }
}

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

    /// <summary>Which query names each of <see cref="Tables"/>, for a column without a qualifier.</summary>
    public SqlScopes Scopes { get; init; } = SqlScopes.None;

    /// <summary>
    /// A statement without <c>;</c> before a <c>BEGIN</c>/<c>DECLARE</c> block: the splitter keeps both up to the
    /// <c>/</c> line rather than cut the block's body into statements of their own (<see cref="SqlSplitter.Split"/>).
    /// </summary>
    public bool RunsIntoBlock { get; init; }

    /// <summary>A query with a PL/SQL function in it (<c>WITH FUNCTION …</c>): kept whole up to the <c>/</c> line and refused (review 3.83.0 SQL run, A32).</summary>
    public bool DeclaresFunction { get; init; }

    /// <summary>A literal the server may read otherwise (<see cref="SqlClassifier.HasUncertainText"/>): the session's guard refuses it.</summary>
    public bool HasUncertainText { get; init; }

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
        _ when DeclaresFunction => QueryText.SqlRejectWithFunction,
        _ when HasUncertainText && !IsDdl => QueryText.SqlRejectUncertainText,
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

    /// <summary>Words a condition follows: a parenthesis behind one groups.</summary>
    private static readonly HashSet<string> BeforeCondition = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "AND", "OR", "ON", "NOT", "WHEN", "HAVING",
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
        var (tables, inlineViews, uses) = TablesOf(tokens);
        var runsIntoBlock = kind is not (SqlStatementKind.Trigger or SqlStatementKind.SystemTrigger or SqlStatementKind.PlSqlObject or SqlStatementKind.PlSql)
            && tokens.SkipLast(1).Any(t => t.IsSymbol(";"));
        var (scopes, parents) = ScopesOf(tokens);
        return kind is SqlStatementKind.Trigger or SqlStatementKind.SystemTrigger
            ? new SqlStatementInfo(kind, first, [], hasWhere, forUpdate, tables, []) { InlineViews = inlineViews }
            : new SqlStatementInfo(kind, first, binds, hasWhere, forUpdate, tables, [.. BindUsesOf(tokens, scopes), .. InsertedBindsOf(tokens)])
            {
                InlineViews = inlineViews,
                Scopes = new SqlScopes(parents, ScopesAt(tokens, scopes, uses)),
                DeclaresFunction = SqlClassifier.DeclaresFunctionAnywhere(tokens),
                HasUncertainText = SqlClassifier.HasUncertainText(tokens),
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
    /// The objects of the schema's structure a DDL statement changes itself (WP-120): the table of <see cref="DdlTableOf"/>, else what
    /// <c>CREATE</c>, <c>ALTER</c> or <c>DROP</c> names, and for a rename the new name as well. Empty for anything else (GRANT, a sequence).
    /// </summary>
    internal static IReadOnlyList<Compare.OwnDdl> DdlObjectsOf(string statement)
    {
        var tokens = SqlTokenizer.Significant(statement);
        if (tokens.Count < 3)
        {
            return [];
        }

        var found = new List<Compare.OwnDdl>();
        void Take(Compare.OwnDdlKind kind, SqlTableReference? target)
        {
            if (target is not null)
            {
                found.Add(new(kind, target.Owner, target.Name) { Drops = tokens[0].IsWord("DROP") });
            }
        }

        if (DdlTableOf(statement) is { } table)
        {
            Take(Compare.OwnDdlKind.Object, table);
            var to = tokens[0].IsWord("RENAME") ? tokens.FindIndex(t => t.IsWord("TO"))
                : tokens[0].IsWord("ALTER") || tokens[0].IsWord("FLASHBACK") ? tokens.FindIndex(t => t.IsWord("RENAME")) is var rename and > 0 && rename + 1 < tokens.Count && tokens[rename + 1].IsWord("TO") ? rename + 1 : -1
                : -1;
            if (to > 0 && DdlName(tokens, to + 1) is { } renamed)
            {
                found.Add(new(Compare.OwnDdlKind.Object, table.Owner, renamed));
            }

            return found;
        }

        if (tokens[0].IsWord("CREATE") || tokens[0].IsWord("ALTER") || tokens[0].IsWord("DROP"))
        {
            // Behind CREATE only OR REPLACE, NO FORCE, [NON]EDITIONABLE, GLOBAL TEMPORARY … come before the type; any other word ends the search.
            for (var i = 1; i < tokens.Count - 1; i++)
            {
                var token = tokens[i];
                if (token.IsWord("VIEW") && tokens[i + 1].IsWord("LOG") && i + 2 < tokens.Count && tokens[i + 2].IsWord("ON"))
                {
                    break; // a materialized view log: not in the structure
                }

                if (token.IsWord("TABLE") || token.IsWord("VIEW"))
                {
                    Take(Compare.OwnDdlKind.Object, DdlTargetAt(tokens, i + 1));
                    break;
                }

                if (token.IsWord("INDEX"))
                {
                    Take(Compare.OwnDdlKind.Index, DdlTargetAt(tokens, i + 1));
                    break;
                }

                if (token.IsWord("PACKAGE") || token.IsWord("PROCEDURE") || token.IsWord("FUNCTION") || token.IsWord("TRIGGER"))
                {
                    Take(Compare.OwnDdlKind.Unit, DdlTargetAt(tokens, tokens[i + 1].IsWord("BODY") ? i + 2 : i + 1));
                    break;
                }

                if (!DdlModifiers.Any(token.IsWord))
                {
                    break; // SEQUENCE, SYNONYM, TYPE, USER …
                }
            }
        }

        return found;
    }

    private static readonly string[] DdlModifiers =
        ["OR", "REPLACE", "NO", "FORCE", "EDITIONABLE", "NONEDITIONABLE", "EDITIONING", "GLOBAL", "PRIVATE", "TEMPORARY", "SHARDED", "DUPLICATED", "IMMUTABLE", "BLOCKCHAIN", "MATERIALIZED"];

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
                next = AfterSearchAndCycle(tokens, CloseOf(tokens, cte.Body) + 1);
                if (next >= tokens.Count || !tokens[next].IsSymbol(","))
                {
                    break;
                }

                next++;
            }
        }

        return names;
    }

    /// <summary>
    /// Behind <c>SEARCH … SET x</c> and <c>CYCLE … SET x TO … DEFAULT …</c> of a recursive expression: the comma of the next one, not of their
    /// column lists. Without it every later expression counted as an unknown table (deep review 3.84.0 sql-tools, A18).
    /// </summary>
    private static int AfterSearchAndCycle(List<SqlToken> tokens, int next)
    {
        while (next < tokens.Count && (tokens[next].IsWord("SEARCH") || tokens[next].IsWord("CYCLE")))
        {
            while (next < tokens.Count && !tokens[next].IsWord("SET") && !tokens[next].IsWord("SELECT"))
            {
                next++;
            }

            next += next < tokens.Count && tokens[next].IsWord("SET") ? 2 : 0; // SET name
            if (next + 3 < tokens.Count && tokens[next].IsWord("TO") && tokens[next + 2].IsWord("DEFAULT"))
            {
                next += 4;
            }
        }

        return next;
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
    /// Tables after FROM (and the commas of its list), JOIN, INTO, USING and an UPDATE or DELETE that starts a statement – also one of a
    /// block, there also behind <c>FORALL i IN …</c> –, with their aliases. Subqueries
    /// in FROM are skipped as tables; their own FROM counts at a deeper level, their alias is an inline view. The FROM of
    /// <c>EXTRACT(YEAR FROM d)</c>, <c>TRIM(LEADING '0' FROM n)</c> and <c>NTH_VALUE(n, 2) FROM FIRST</c> names a value, not a table, nor
    /// does the USING within the arguments of a function (review WP-108, 1; deep review 3.84.0 sql-tools, A18).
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
        var call = new Stack<bool>(); // per open parenthesis: the arguments of a function, whose USING names a character set or a column
        var forAll = false; // behind the bounds of a FORALL, up to its statement: noted here, a look back for each UPDATE would not be one pass
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.IsSymbol("("))
            {
                opened.Push(StartsInlineView(tokens, i, fromListDepth.Contains(depth)));
                valueFrom.Push(i > 0 && (tokens[i - 1].IsWord("EXTRACT") || tokens[i - 1].IsWord("TRIM")));
                call.Push(i > 0 && tokens[i - 1].Kind == SqlTokenKind.Word && i + 1 < tokens.Count && !tokens[i + 1].IsWord("SELECT") && !tokens[i + 1].IsWord("WITH"));
                depth++;
                continue;
            }

            if (token.IsSymbol(")"))
            {
                fromListDepth.Remove(depth);
                depth = Math.Max(0, depth - 1);
                valueFrom.TryPop(out _);
                call.TryPop(out _);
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

            // TRANSLATE(n USING NCHAR_CS), CHR(8364 USING NCHAR_CS), PREDICTION(m USING a); NTH_VALUE(n, 2) FROM FIRST OVER (…).
            if (token.IsWord("FROM") && valueFrom.TryPeek(out var ofValue) && ofValue || token.IsWord("USING") && call.TryPeek(out var ofCall) && ofCall
                || token.IsWord("FROM") && i > 0 && tokens[i - 1].IsSymbol(")") && i + 2 < tokens.Count && (tokens[i + 1].IsWord("FIRST") || tokens[i + 1].IsWord("LAST"))
                && (tokens[i + 2].IsWord("OVER") || tokens[i + 2].IsWord("RESPECT") || tokens[i + 2].IsWord("IGNORE")))
            {
                continue;
            }

            var changesRows = token.IsWord("UPDATE") || token.IsWord("DELETE");
            var startsChange = changesRows && (forAll || StartsStatement(tokens, i));
            if (token.IsWord("FORALL"))
            {
                forAll = i + 2 < tokens.Count && tokens[i + 2].IsWord("IN") && StartsStatement(tokens, i); // else a column of that name
            }
            else if (changesRows || token.IsWord("INSERT") || token.IsWord("MERGE") || token.IsSymbol(";"))
            {
                forAll = false;
            }

            var startsReference = token.IsWord("FROM") || token.IsWord("JOIN") || token.IsWord("INTO") || token.IsWord("USING")
                                  || (startsChange
                                      && !(i + 1 < tokens.Count && tokens[i + 1].IsWord("FROM"))) // DELETE t: Oracle takes it without FROM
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
    /// Per token the number of its query (<see cref="SqlScopes"/>), and per query the one around it. Every SELECT that does not begin
    /// the statement begins one, also that of an INSERT and the later ones of a set operation: as one query, a column followed the
    /// first table in the text (code review R17).
    /// The branches of a set operation stand beside each other in the query around them, never one in the other: they do not see
    /// each other's tables, and a chain of thousands would be walked for each bind.
    /// </summary>
    private static (int[] Scopes, List<int> Parents) ScopesOf(List<SqlToken> tokens)
    {
        var scopes = new int[tokens.Count];
        var parents = new List<int> { -1 };
        var opened = new Stack<(int Scope, int Around)>(); // per open parenthesis what counts again behind it
        var scope = 0;
        var around = 0; // the query the parenthesis stands in, or the statement
        for (var i = 0; i < tokens.Count; i++)
        {
            scopes[i] = scope;
            if (tokens[i].IsSymbol("("))
            {
                opened.Push((scope, around));
                around = scope;
            }
            else if (tokens[i].IsSymbol(")") && opened.TryPop(out var outer))
            {
                (scope, around) = outer;
            }
            else if (tokens[i].IsSymbol(";") && opened.Count == 0)
            {
                parents.Add(-1);
                scope = around = parents.Count - 1;
            }
            else if (tokens[i].IsWord("SELECT") && i > 0 && !tokens[i - 1].IsSymbol(";")) // there it is the statement itself
            {
                parents.Add(around);
                scopes[i] = scope = parents.Count - 1;
            }
        }

        return (scopes, parents);
    }

    /// <summary>Per token the number of its query, per query the one around it, per table the query that names it.</summary>
    internal static (int[] OfTokens, List<int> Parents, List<int> OfTables) ScopesOf(List<SqlToken> tokens, List<SqlTableUse> uses)
    {
        var (scopes, parents) = ScopesOf(tokens);
        return (scopes, parents, ScopesAt(tokens, scopes, uses));
    }

    /// <summary>The query of each table; the uses stand in the order of the tokens.</summary>
    private static List<int> ScopesAt(List<SqlToken> tokens, int[] scopes, List<SqlTableUse> uses)
    {
        var found = new List<int>(uses.Count);
        for (var i = 0; i < tokens.Count && found.Count < uses.Count; i++)
        {
            if (tokens[i].Start == uses[found.Count].Name.Start)
            {
                found.Add(scopes[i]);
            }
        }

        return found;
    }

    private static bool StartsStatement(List<SqlToken> tokens, int i) => i == 0 || tokens[i - 1].IsSymbol(";") || tokens[i - 1].IsSymbol(">")
        || tokens[i - 1].IsWord("BEGIN") || tokens[i - 1].IsWord("THEN") || tokens[i - 1].IsWord("ELSE") || tokens[i - 1].IsWord("LOOP");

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
    /// also inside text functions (<c>UPPER(RTRIM(col)) LIKE UPPER(:b)</c>) and with <c>NOT</c> before the operator (review 3.83.0
    /// SQL run, A4: it was taken for the column, and a CHAR column was compared without its padding).
    /// </summary>
    private static List<SqlBindUse> BindUsesOf(List<SqlToken> tokens, int[] scopes)
    {
        var uses = new List<SqlBindUse>();
        var walked = (Bind: -1, Column: ((string? Qualifier, string Column)?)null);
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
                column = ColumnOfOperator(tokens, left);
            }
            else if (right + 1 < tokens.Count && IsComparison(tokens[right]))
            {
                column = ColumnAfter(tokens, right + 1);
            }
            else if (right + 2 < tokens.Count && tokens[right].IsWord("NOT") && IsComparison(tokens[right + 1]))
            {
                column = ColumnAfter(tokens, right + 2);
            }
            else if (k >= 2 && tokens[k - 1].IsWord("BETWEEN"))
            {
                column = ColumnOfOperator(tokens, k - 1);
            }
            else if (k >= 4 && tokens[k - 1].IsWord("AND") && tokens[k - 3].IsWord("BETWEEN"))
            {
                column = ColumnOfOperator(tokens, k - 3);
            }
            else
            {
                column = InListColumn(tokens, k, walked);
                walked = (k, column);
            }

            if (column is { } c)
            {
                uses.Add(new SqlBindUse(bind, c.Qualifier, c.Column) { Scope = c.Qualifier is null ? scopes[k] : 0 });
            }
        }

        return uses;
    }

    /// <summary>
    /// Binds that stand alone at their place in <c>INSERT INTO t (a, b) VALUES (:x, :y)</c>, with the column at that place – also
    /// of <c>INSERT ALL</c>, a MERGE and inside a block. Without them a text went into an NVARCHAR2 column in the database character
    /// set, and an empty number ran as NULL (review 3.83.0 SQL run, A5). An INSERT without a column list names none.
    /// </summary>
    private static List<SqlBindUse> InsertedBindsOf(List<SqlToken> tokens)
    {
        var uses = new List<SqlBindUse>();
        SqlTableReference? target = null;
        for (var i = 0; i < tokens.Count; i++)
        {
            int open;
            if (tokens[i].IsWord("INTO") && ReferenceAt(tokens, i + 1, 0) is { } into)
            {
                (target, open) = (into.Table, into.Next);
            }
            else if (tokens[i].IsWord("INSERT"))
            {
                open = i + 1; // MERGE … WHEN NOT MATCHED THEN INSERT (…): its table is the one after MERGE INTO
            }
            else
            {
                continue;
            }

            if (target is not { } table || PlacesOf(tokens, open) is not { } columns || !(columns.End < tokens.Count && tokens[columns.End].IsWord("VALUES"))
                || PlacesOf(tokens, columns.End + 1) is not { } values)
            {
                continue;
            }

            for (var place = 0; place < Math.Min(columns.Places.Count, values.Places.Count); place++)
            {
                var (from, to) = values.Places[place];
                var bind = to - from == 1 ? from : -1;
                if (bind < 0 && (to - from) % 3 == 1) // UPPER(TRIM(:b)): three tokens for each function
                {
                    var middle = from + ((to - from - 1) / 3 * 2);
                    bind = tokens[middle].Kind == SqlTokenKind.Bind && Unwrapped(tokens, middle) == (from - 1, to) ? middle : -1;
                }

                if (bind >= 0 && tokens[bind].Kind == SqlTokenKind.Bind && Name(tokens, columns.Places[place].To - 1) is { } column)
                {
                    uses.Add(new SqlBindUse(tokens[bind].Value, table.Alias ?? table.Name, column));
                }
            }

            i = values.End - 1;
        }

        return uses;
    }

    /// <summary>The places of the list in parentheses at <paramref name="open"/>, each from its first token to behind its last; null if none starts there.</summary>
    private static (List<(int From, int To)> Places, int End)? PlacesOf(List<SqlToken> tokens, int open)
    {
        if (open >= tokens.Count || !tokens[open].IsSymbol("("))
        {
            return null;
        }

        var places = new List<(int, int)>();
        var (depth, from) = (0, open + 1);
        for (var i = open; i < tokens.Count; i++)
        {
            if (tokens[i].IsSymbol("("))
            {
                depth++;
            }
            else if ((tokens[i].IsSymbol(")") && --depth == 0) || (tokens[i].IsSymbol(",") && depth == 1))
            {
                places.Add((from, i));
                from = i + 1;
                if (depth == 0)
                {
                    return (places, i + 1);
                }
            }
        }

        return null;
    }

    /// <param name="last">The bind walked back from before and what that found, also nothing: the walk stops there – walking the whole
    /// list for every bind made a list of 1,000 binds quadratic (review WP-76), and one that is no <c>IN</c> list still was
    /// (<c>SELECT :a, :b, …</c>; code review R23, 1: 60 KB took 13 seconds).</param>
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

        return i >= 2 && tokens[i].IsSymbol("(") && tokens[i - 1].IsWord("IN") ? ColumnOfOperator(tokens, i - 1) : null;
    }

    /// <summary>
    /// The tokens left and right of the bind at <paramref name="k"/> outside the text functions (<c>UPPER(:b)</c>) and the plain
    /// parentheses around it (<c>col = (:b)</c>) – not those of a list or another function: <c>IN (:b)</c>, <c>VALUES (:b)</c>.
    /// </summary>
    private static (int Left, int Right) Unwrapped(List<SqlToken> tokens, int k)
    {
        var (left, right) = (k - 1, k + 1);
        while (left >= 1 && tokens[left].IsSymbol("(") && right < tokens.Count && tokens[right].IsSymbol(")"))
        {
            if (IsTextFunction(tokens[left - 1]))
            {
                left -= 2;
            }
            else if (OpensCondition(tokens[left - 1]))
            {
                left--;
            }
            else
            {
                break;
            }

            right++;
        }

        return (left, right);
    }

    /// <summary>A parenthesis behind <paramref name="before"/> only groups: it is none of a function, a list or a subquery.</summary>
    private static bool OpensCondition(SqlToken before) =>
        before.IsSymbol("(") || IsComparison(before) || (before.Kind == SqlTokenKind.Word && BeforeCondition.Contains(before.Value));

    private static bool IsTextFunction(SqlToken token) => token.Kind == SqlTokenKind.Word && TextFunctions.Contains(token.Value);

    /// <summary>The column left of the operator at <paramref name="i"/>, before its <c>NOT</c> if it has one.</summary>
    private static (string? Qualifier, string Column)? ColumnOfOperator(List<SqlToken> tokens, int i) =>
        ColumnBefore(tokens, i >= 1 && tokens[i - 1].IsWord("NOT") ? i - 2 : i - 1);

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
