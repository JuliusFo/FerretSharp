using System.Text.Json;
using FerretSharp.Core.Query;

namespace FerretSharp.UI.Tests;

/// <summary>
/// sql-formatter as the app runs it (<c>js/sqlFormat.js</c>, WP-111) on Oracle SQL of everyday kinds: it reads each
/// statement, and what it gives back has the same tokens as the editor's tokenizer sees them (<see cref="SqlFormat.SameTokens"/>)
/// – with every keyword case and both indents. A statement it gets wrong would only stay as it is (the check in
/// <see cref="SqlFormat"/>); this test says which ones do, after an upgrade of the library.
/// </summary>
public sealed class SqlFormatCorpusTests
{
    private static readonly string[] Corpus =
    [
        "select a.id, b.name, count(*) cnt from kunde a join bestellung b on b.kunde_id = a.id where a.status in ('O','G') and b.datum > :von group by a.id, b.name having count(*) > 1 order by 3 desc",
        "with x as (select * from dual), y as (select 1 n from x) select q'[it's]' t, \"Lower\".x, nq'{a}', n'ä' from x, y -- tail\nwhere 1 = 1",
        "select /*+ index(t ix_t) */ * from t where rownum <= 10 for update nowait",
        "select a.* from t a, u b where a.id = b.id(+) and connect_by_root a.x = 1 start with a.p is null connect by prior a.id = a.p",
        "select x from t$t#1 order by x nulls last offset 10 rows fetch next 10 rows only",
        "select listagg(x, ',') within group (order by x) over (partition by y), row_number() over (order by z desc) rn from t",
        "select * from (select k, v from t) pivot (sum(v) for k in ('A' as a, 'B' as b))",
        "select case when a > 0 then 'p' when a < 0 then 'n' else 'z' end, decode(b, 1, 'x', 'y'), nvl(c, 0), cast(d as varchar2(10 char)) from t",
        "select * from t where d > date '2020-01-01' and ts < timestamp '2020-01-01 00:00:00' and x between 1 and 2 and y like 'a%' escape '\\' and z is not null",
        "select * from t where exists (select 1 from u where u.id = t.id) and t.k not in (select k from v union all select k from w minus select 1 from dual)",
        "select \"k\".\"ID\" \"Id\", \"k\".\"NAME\" \"Name\" from \"SHOP\".\"KUNDE\" \"k\" where \"k\".\"ID\" = :p__linq__0 fetch first 1 rows only",
        "select a, /* multi\n   line */ b from t -- c1\nwhere x = 1 -- c2\nand y = 2",
        "select 1.5e-3, -2, .5, 'it''s' from dual where a <> 1 and b != 2 and c ^= 3 and d || 'x' = 'y'",
        "insert into t (a, b, c) values (:a, :b, sysdate)",
        "insert into t (a, b) select x, y from u where u.k = :k",
        "update t set a = a || 'x', b = (select max(b) from u where u.id = t.id) where id in (select id from u where u.k <> 1)",
        "delete from t where created < sysdate - 30 and status = 'X'",
        "merge into t using (select 1 id, 'a' v from dual) s on (t.id = s.id) when matched then update set t.v = s.v when not matched then insert (id, v) values (s.id, s.v)",
        "create table t (id number(10) not null, name varchar2(100 char), created date default sysdate, constraint t_pk primary key (id))",
        "create index ix_t_name on t (upper(name), created desc)",
        "alter table t add constraint t_fk foreign key (u_id) references u (id) on delete cascade",
        "create or replace view v as select a, b from t where c = 1",
        "comment on column t.name is 'The name'",
        "grant select on t to someone",
        "select * from t where a = :1 and b = :name and c = &sub",
    ];

    [Fact]
    public async Task Sql_formatter_reads_everyday_oracle_sql_and_keeps_its_tokens()
    {
        var failures = new List<string>();
        foreach (var (keywordCase, indent) in new[] { ("Upper", 4), ("Lower", 2), ("AsWritten", 4) })
        {
            var input = JsonSerializer.Serialize(new { statements = Corpus, options = new { keywordCase, indent } });
            var (code, output) = await JsTests.RunNodeAsync([Path.Combine("tests", "js", "sqlFormatCorpus.mjs")], input);
            Assert.True(code == 0, output);

            var results = JsonSerializer.Deserialize<string?[]>(output)!;
            Assert.Equal(Corpus.Length, results.Length);
            for (var i = 0; i < Corpus.Length; i++)
            {
                if (results[i] is not { } result)
                {
                    failures.Add($"{keywordCase}: not read: {Corpus[i]}");
                }
                else if (!SqlFormat.SameTokens(Corpus[i], result))
                {
                    failures.Add($"{keywordCase}: tokens changed: {Corpus[i]}\n→ {result}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n\n", failures));
    }

    /// <summary>sql-formatter through <c>sqlFormat.js</c> in Node, as the app's <see cref="SqlFormatting"/> runs it in the WebView.</summary>
    private sealed class NodeFormatter : ISqlFormatter
    {
        public async Task<IReadOnlyList<string?>> FormatAsync(IReadOnlyList<string> statements, SqlFormatOptions options, CancellationToken cancellationToken)
        {
            var input = JsonSerializer.Serialize(new { statements, options = new { keywordCase = options.KeywordCase.ToString(), indent = options.Blanks } });
            var (code, output) = await JsTests.RunNodeAsync([Path.Combine("tests", "js", "sqlFormatCorpus.mjs")], input);
            Assert.True(code == 0, output);
            return JsonSerializer.Deserialize<string?[]>(output)!;
        }
    }

    /// <summary>
    /// The whole way with the real library (review WP-111): a column named BEGIN, which sql-formatter puts at the start of a
    /// line where the splitter would see a block, stays as written; a block comment keeps its lines; the script cuts into the
    /// same statements as before.
    /// </summary>
    [Fact]
    public async Task A_script_formatted_with_the_library_cuts_into_the_same_statements_and_keeps_its_comments()
    {
        const string script = "select x, begin b from t;\n/*\n  |  keep\n  +--- this\n*/\ndelete from u where a = 1 /* x\n     y */ and b = 2;\n";

        var result = await SqlFormat.FormatAsync(script, 0, 0, new NodeFormatter(), SqlFormatOptions.Default, TestContext.Current.CancellationToken);
        var text = result.Apply(script);

        Assert.StartsWith("select x, begin b from t;\n/*\n  |  keep\n  +--- this\n*/\nDELETE FROM u\n", text, StringComparison.Ordinal);
        Assert.Contains("/* x\n     y */", text, StringComparison.Ordinal);
        Assert.Equal(SqlSplitter.Split(script).Count, SqlSplitter.Split(text).Count);
        Assert.Equal((1, 1), (result.Formatted, result.Unreadable));
    }
}
