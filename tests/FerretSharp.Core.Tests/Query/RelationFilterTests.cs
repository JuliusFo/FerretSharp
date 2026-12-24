using System.Text.Json;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Links;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.Core.Tests.Query;

/// <summary>Relation filters (WP-80, ADR 0076): SQL, checks, and the way through files, presets and links.</summary>
public class RelationFilterTests
{
    private static ColumnInfo Col(string name, string type = "NUMBER", bool nullable = true) =>
        new(name, type, type == "VARCHAR2" ? 50 : null, false, null, null, nullable, false, null, 0);

    private static TableDetails Table(string name, params ColumnInfo[] columns) =>
        new(new TableSummary("APP", name, TableKind.Table), columns, [columns[0].Name], [], false);

    private static readonly TableDetails Kunden = Table("KUNDEN", Col("ID", nullable: false), Col("NAME", "VARCHAR2"), Col("CHEF_ID"));
    private static readonly TableDetails Auftrag = Table("AUFTRAG", Col("ID", nullable: false), Col("KUNDE_ID"), Col("STATUS", "VARCHAR2"));
    private static readonly TableDetails Position = Table("POSITION", Col("AUFTRAG_ID", nullable: false), Col("NR", nullable: false), Col("MENGE"));
    private static readonly TableDetails Lieferung = Table("LIEFERUNG", Col("ID", nullable: false), Col("AUFTRAG_ID"), Col("POS_NR"));

    private static ForeignKeyInfo Fk(TableDetails from, string[] fromColumns, TableDetails to, string[] toColumns, FkSource source = FkSource.Declared) =>
        new($"FK_{from.Table.Name}_{fromColumns[0]}", from.Table.Ref, fromColumns, to.Table.Ref, toColumns, source);

    private static readonly ForeignKeyInfo AuftragKunde = Fk(Auftrag, ["KUNDE_ID"], Kunden, ["ID"]);
    private static readonly ForeignKeyInfo PositionAuftrag = Fk(Position, ["AUFTRAG_ID"], Auftrag, ["ID"]);
    private static readonly ForeignKeyInfo LieferungPosition = Fk(Lieferung, ["AUFTRAG_ID", "POS_NR"], Position, ["AUFTRAG_ID", "NR"]);
    private static readonly ForeignKeyInfo Chef = Fk(Kunden, ["CHEF_ID"], Kunden, ["ID"], FkSource.Convention);

    private static readonly RelatedTables Tables = new(new[] { Kunden, Auftrag, Position, Lieferung }.ToDictionary(t => t.Table.Ref).GetValueOrDefault);

    private static readonly RelationLookup Relations = Lookup(AuftragKunde, PositionAuftrag, LieferungPosition, Chef);

    private static RelationLookup Lookup(params ForeignKeyInfo[] relations)
    {
        var graph = new RelationGraph(relations);
        return new(graph.ParentsOf, graph.ChildrenOf);
    }

    private static RelationFilterStep Step(ForeignKeyInfo relation, bool toChild) => RelationFilterStep.Of(relation, toChild, Kunden.Table.Ref);

    private static readonly RelationFilterStep Orders = Step(AuftragKunde, toChild: true);
    private static readonly RelationFilterStep Items = Step(PositionAuftrag, toChild: true);

    private static FilterCondition Filter(RelationMatch match, RelationFilterStep[] steps, params FilterCondition[] conditions) =>
        FilterCondition.Over(new RelationFilter(match, steps, conditions));

    private static QuerySpec Count(params FilterCondition[] filters) => QueryBuilder.BuildCount(Kunden, RowFilter.Of(filters).With(Tables));

    /// <summary>What follows the statement's WHERE, the lines of a subquery joined.</summary>
    private static string WhereOf(string sql) => OneLine(sql[(sql.IndexOf("WHERE ", StringComparison.Ordinal) + 6)..]);

    private static string OneLine(string sql) =>
        System.Text.RegularExpressions.Regex.Replace(sql.Replace("(\n          ", "(", StringComparison.Ordinal), "\n {10,}", " ");

    [Fact]
    public void A_path_is_one_exists_with_joins_and_its_conditions_beside_the_other_rows()
    {
        var query = Count(
            FilterCondition.Of("NAME", FilterOperator.Equals, "Meier"),
            Filter(RelationMatch.Has, [Orders, Items],
                FilterCondition.Of("MENGE", FilterOperator.Gt, "5"),
                FilterCondition.Of("NR", FilterOperator.Equals, "1") with { Group = new(1, FilterGroupKind.Any) },
                FilterCondition.Of("NR", FilterOperator.Equals, "2") with { Group = new(1, FilterGroupKind.Any) }));

        Assert.Equal(
            "t.\"NAME\" = :p0\n   AND EXISTS (SELECT 1 FROM \"APP\".\"AUFTRAG\" r1 JOIN \"APP\".\"POSITION\" r2 ON r2.\"AUFTRAG_ID\" = r1.\"ID\""
            + " WHERE r1.\"KUNDE_ID\" = t.\"ID\" AND r2.\"MENGE\" > :p1 AND (r2.\"NR\" = :p2 OR r2.\"NR\" = :p3))",
            WhereOf(query.Sql));
        Assert.Equal(["p0", "p1", "p2", "p3"], query.Parameters.Select(p => p.Name));
        Assert.Equal(OracleTypeHint.Number, query.Parameters[1].Type); // bound by the type of the table the path leads to
        Assert.True(OracleSession.IsReadOnlyStatement(query.Sql));
    }

    [Fact]
    public void Has_none_negates_the_whole_path_also_over_composite_keys_and_the_own_table()
    {
        Assert.Equal(
            "NOT EXISTS (SELECT 1 FROM \"APP\".\"AUFTRAG\" r1 JOIN \"APP\".\"POSITION\" r2 ON r2.\"AUFTRAG_ID\" = r1.\"ID\""
            + " JOIN \"APP\".\"LIEFERUNG\" r3 ON r3.\"AUFTRAG_ID\" = r2.\"AUFTRAG_ID\" AND r3.\"POS_NR\" = r2.\"NR\" WHERE r1.\"KUNDE_ID\" = t.\"ID\")",
            WhereOf(Count(Filter(RelationMatch.HasNone, [Orders, Items, Step(LieferungPosition, toChild: true)])).Sql));
        Assert.Equal("NOT EXISTS (SELECT 1 FROM \"APP\".\"KUNDEN\" r1 WHERE r1.\"ID\" = t.\"CHEF_ID\")",
            WhereOf(Count(Filter(RelationMatch.HasNone, [Step(Chef, toChild: false)])).Sql));
    }

    /// <summary>Time travel: every table of the path at the tab's point, by the one bind (or as the number in the text shown).</summary>
    [Fact]
    public void Every_table_of_the_path_is_read_at_the_point_of_the_statement()
    {
        var filter = RowFilter.Of([Filter(RelationMatch.Has, [Orders, Items], FilterCondition.Of("NR", FilterOperator.Equals, "1"))]).With(Tables);
        foreach (var (sql, parameters) in new[]
                 {
                     (QueryBuilder.BuildSelect(Kunden, filter, [], new(0, 10), 42).Sql, QueryBuilder.BuildSelect(Kunden, filter, [], new(0, 10), 42).Parameters),
                     (QueryBuilder.BuildSelectAll(Kunden, filter, [], 42).Sql, QueryBuilder.BuildSelectAll(Kunden, filter, [], 42).Parameters),
                     (QueryBuilder.BuildCount(Kunden, filter, 42).Sql, QueryBuilder.BuildCount(Kunden, filter, 42).Parameters),
                     (QueryBuilder.BuildColumnValues(Kunden, [0], filter, [], true, 42).Sql, QueryBuilder.BuildColumnValues(Kunden, [0], filter, [], true, 42).Parameters),
                 })
        {
            Assert.Equal(3, sql.Split(" AS OF SCN :p_asof ").Length - 1);
            Assert.Single(parameters, p => p.Name == "p_asof");
            Assert.Equal(parameters.Count, parameters.Select(p => p.Name).Distinct().Count());
        }

        Assert.Equal(3, QueryBuilder.BuildSelectStar(Kunden, filter, [], 42).Sql.Split(" AS OF SCN 42 ").Length - 1);
    }

    /// <summary>In the subquery a plain "ID" would be the order's own: the tab's column carries the alias of the grid's statement.</summary>
    [Fact]
    public void As_a_sql_condition_the_columns_of_the_tabs_table_are_named_by_its_alias()
    {
        var text = QueryBuilder.ConditionText(Kunden, RowFilter.Of([
            FilterCondition.Of("NAME", FilterOperator.Equals, "Meier"),
            Filter(RelationMatch.HasNone, [Orders], FilterCondition.Of("STATUS", FilterOperator.Equals, "OFFEN"))]).With(Tables));

        Assert.Equal("NAME = 'Meier'\nAND NOT EXISTS (SELECT 1 FROM APP.AUFTRAG r1 WHERE r1.KUNDE_ID = t.ID AND r1.STATUS = 'OFFEN')", OneLine(text));
        Assert.Null(WhereCondition.Problem(text));
        Assert.Contains("\" t\n", QueryBuilder.BuildCount(Kunden, RowFilter.Where(text)).Sql, StringComparison.Ordinal);
    }

    public static TheoryData<string, FilterCondition> Refused => new()
    {
        { "Die Struktur von FEHLT ist nicht geladen.", Filter(RelationMatch.Has, [Orders with { Table = "FEHLT" }]) },
        { "AUFTRAG hat keine Spalte WEG.", Filter(RelationMatch.Has, [Orders with { ToColumns = ["WEG"] }]) },
        { "KUNDEN hat keine Spalte WEG.", Filter(RelationMatch.Has, [Orders with { FromColumns = ["WEG"] }]) },
        { "Keine Beziehung gewählt.", Filter(RelationMatch.Has, []) },
        { "Ein Beziehungsfilter geht über höchstens 5 Tabellen.", Filter(RelationMatch.Has, [.. Enumerable.Repeat(Orders, 6)]) },
        { "Ein Beziehungsfilter kann keinen weiteren enthalten.", Filter(RelationMatch.Has, [Orders], Filter(RelationMatch.Has, [Items])) },
        { "Ein Beziehungsfilter kann nicht in einer Gruppe stehen.", Filter(RelationMatch.Has, [Orders]) with { Group = new(1, FilterGroupKind.Any) } },
        { "Spalte WEG existiert nicht.", Filter(RelationMatch.Has, [Orders], FilterCondition.Of("WEG", FilterOperator.IsNull)) },
    };

    /// <summary>What cannot be checked is refused, never left out: the grid would show other rows than the filter bar says.</summary>
    [Theory]
    [MemberData(nameof(Refused))]
    public void A_filter_that_cannot_be_applied_is_an_error(string message, FilterCondition filter)
    {
        Assert.Equal(message, Assert.Single(QueryBuilder.Validate(Kunden, [filter], Tables)).Value);
        Assert.Throws<QueryValidationException>(() => Count(filter));
    }

    [Fact]
    public void Its_values_count_towards_the_limit_and_without_its_tables_or_in_a_diff_it_is_refused()
    {
        var many = FilterCondition.Of("NR", FilterOperator.In, [.. Enumerable.Range(1, 6000).Select(i => $"{i}")]);
        var filter = Filter(RelationMatch.Has, [Orders, Items], many);

        Assert.Empty(QueryBuilder.Validate(Kunden, [filter], Tables));
        Assert.Equal([1], QueryBuilder.Validate(Kunden, [filter, filter], Tables).Keys);
        Assert.Throws<QueryValidationException>(() => QueryBuilder.BuildCount(Kunden, RowFilter.Of([filter])));
        Assert.Throws<QueryValidationException>(() => QueryBuilder.BuildDiff(Kunden, [filter], 1, 10));
        Assert.DoesNotContain("EXISTS", QueryBuilder.BuildDiff(Kunden, [filter with { Enabled = false }], 1, 10).Sql, StringComparison.Ordinal); // code review, 1
    }

    [Fact]
    public void Steps_offered_name_each_relationship_once_the_inferred_ones_last()
    {
        var twice = AuftragKunde with { Name = "X", Source = FkSource.ClrModel };

        var steps = Lookup(AuftragKunde, twice, Chef).StepsFrom(Kunden.Table.Ref, Kunden.Table.Ref);

        Assert.Equal([("AUFTRAG", true), ("KUNDEN", false), ("KUNDEN", true)], steps.Select(s => (s.Step.Table, s.Step.ToChild)));
        Assert.Equal([false, true, true], steps.Select(s => s.Relation.IsInferred));
    }

    /// <summary>A preset or link of a database whose schema is named differently, with the constraint's columns in another order.</summary>
    [Fact]
    public void A_filter_from_elsewhere_is_known_by_its_columns_or_comes_disabled()
    {
        var known = Filter(RelationMatch.Has, [Orders, Items, Step(LieferungPosition, true) with { FromColumns = ["NR", "AUFTRAG_ID"], ToColumns = ["POS_NR", "AUFTRAG_ID"] }]);
        var unknown = Filter(RelationMatch.Has, [Orders, Items with { ToColumns = ["NR"] }]);

        var fitted = FilterPresets.Fit(Kunden, [known, unknown], [], Relations);

        Assert.Equal([true, false], fitted.Filters.Select(f => f.Enabled));
        Assert.Equal(["POSITION"], fitted.UnknownRelations);
        Assert.Empty(fitted.MissingColumns);
        Assert.Equal([false, false], FilterPresets.Fit(Kunden, [known, unknown], []).Filters.Select(f => f.Enabled)); // no relationships given: none known
    }

    /// <summary>Code review, 5: a condition on a column the last table does not have here comes disabled and is named, like a row of the table itself.</summary>
    [Fact]
    public void Conditions_from_elsewhere_are_fitted_to_the_table_they_are_on()
    {
        var filter = Filter(RelationMatch.Has, [Orders], FilterCondition.Of("STATUS", FilterOperator.IsNull), FilterCondition.Of("WEG", FilterOperator.IsNull));

        var fitted = FilterPresets.Fit(Kunden, [filter], [], Relations, Tables);

        Assert.Equal(["AUFTRAG.WEG"], fitted.MissingColumns);
        Assert.True(fitted.Filters[0].Enabled);
        Assert.Equal([true, false], fitted.Filters[0].Relation!.Conditions.Select(c => c.Enabled));
        Assert.Empty(QueryBuilder.Validate(Kunden, fitted.Filters, Tables));
        Assert.Same(filter, FilterPresets.Fit(Kunden, [filter], [], Relations).Filters[0]); // not loaded yet: applying names the column
    }

    /// <summary>Code review, 10: taken apart, "A or has orders" would become "A and has orders" without a word.</summary>
    [Fact]
    public void A_file_with_one_in_a_group_or_inside_another_is_refused_not_read_otherwise()
    {
        var group = new FilterGroup(1, FilterGroupKind.Any);
        var rows = FilterCondition.FromFile([FilterCondition.Of("NAME", FilterOperator.IsNull) with { Group = group }, Filter(RelationMatch.Has, [Orders]) with { Group = group }]);
        Assert.Equal("Ein Beziehungsfilter kann nicht in einer Gruppe stehen.", Assert.Single(QueryBuilder.Validate(Kunden, rows, Tables)).Value);

        var nested = FilterCondition.FromFile([Filter(RelationMatch.Has, [Orders], Filter(RelationMatch.Has, [Items]))]);
        Assert.Equal("Ein Beziehungsfilter kann keinen weiteren enthalten.", Assert.Single(QueryBuilder.Validate(Kunden, nested, Tables)).Value);
    }

    private static readonly FilterCondition Whole = Filter(RelationMatch.HasNone, [Orders, Items with { Owner = "LAGER" }],
        FilterCondition.Of("MENGE", FilterOperator.Gt, "5"),
        FilterCondition.Of("NR", FilterOperator.In, "1", "2") with { Group = new(1, FilterGroupKind.None) });

    [Fact]
    public void A_file_brings_it_back_and_a_broken_one_filters_nothing_but_says_so()
    {
        var json = JsonSerializer.Serialize(Whole, JsonSerializerOptions.Web);
        var read = Assert.Single(FilterCondition.FromFile([JsonSerializer.Deserialize<FilterCondition>(json, JsonSerializerOptions.Web)]));
        Assert.True(read.SameAs(Whole));

        var broken = JsonSerializer.Deserialize<FilterCondition>(json.Replace("\"steps\":[", "\"steps\":[null,", StringComparison.Ordinal), JsonSerializerOptions.Web);
        var repaired = Assert.Single(FilterCondition.FromFile([broken]));
        Assert.Equal(("", false, null), (repaired.Column, repaired.Enabled, repaired.Relation));

        // A FerretSharp before WP-80 does not know the property: a row without a column, which it refuses.
        Assert.Equal("Keine Spalte gewählt.", Assert.Single(QueryBuilder.Validate(Kunden, [Whole with { Relation = null }])).Value);
        Assert.DoesNotContain("relation", JsonSerializer.Serialize(FilterCondition.Of("ID", FilterOperator.IsNull), JsonSerializerOptions.Web), StringComparison.Ordinal);
    }

    private static TableLink LinkOf(params FilterCondition[] filters) =>
        TableLink.For(new ConnectionProfile(Guid.NewGuid(), "ERP", ConnectionKind.Test, new HostPortAddress("db", 1521, "X", null), "erp", null, false),
            Kunden.Table.Ref, filters, [], TabMode.Data);

    [Fact]
    public void A_link_brings_it_along_as_version_3_without_the_conditions_switched_off()
    {
        var off = Whole with { Relation = Whole.Relation! with { Conditions = [.. Whole.Relation!.Conditions, FilterCondition.Of("NR", FilterOperator.IsNull) with { Enabled = false }] } };
        var uri = LinkOf(FilterCondition.Of("NAME", FilterOperator.Equals, "a,b"), off).ToUri();

        Assert.StartsWith("ferretsharp://open?v=3&", uri, StringComparison.Ordinal);
        Assert.Contains("&r=1,hasNone,child,,AUFTRAG,1,ID,KUNDE_ID,child,LAGER,POSITION,1,ID,AUFTRAG_ID&h=1,2,MENGE,gt,5&i=1,2,1,none,NR,in,1,2&", uri, StringComparison.Ordinal);
        var read = TableLink.Parse(uri);
        Assert.Null(read.Error);
        Assert.True(read.Link!.Filters[1].SameAs(Whole));
        Assert.StartsWith("ferretsharp://open?v=1&", LinkOf(FilterCondition.Of("NAME", FilterOperator.IsNull)).ToUri(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("r=1,has")]
    [InlineData("r=0,has,child,,AUFTRAG,1,ID,KUNDE_ID")]
    [InlineData("r=1,maybe,child,,AUFTRAG,1,ID,KUNDE_ID")]
    [InlineData("r=1,has,side,,AUFTRAG,1,ID,KUNDE_ID")]
    [InlineData("r=1,has,child,,AUFTRAG,2,ID,KUNDE_ID")]
    [InlineData("r=1,has,child,,AUFTRAG,1,ID,")]
    [InlineData("r=1,has,child,,AUFTRAG,99999999999,ID,KUNDE_ID")]
    [InlineData("r=1,has,child,,AUF%22TRAG,1,ID,KUNDE_ID")]
    [InlineData("r=1,has,child,,AUF%E2%80%AETRAG,1,ID,KUNDE_ID")]
    [InlineData("r=1,has,child,,AUFTRAG,1,ID,KUNDE_ID&r=1,has,child,,AUFTRAG,1,ID,KUNDE_ID")]
    [InlineData("h=1,1,STATUS,isNull")]
    [InlineData("r=1,has,child,,AUFTRAG,1,ID,KUNDE_ID&h=1,2,STATUS,isNull")]
    [InlineData("r=1,has,child,,AUFTRAG,1,ID,KUNDE_ID&h=1,1,STATUS,equals")]
    [InlineData("r=1,has,child,,AUFTRAG,1,ID,KUNDE_ID&h=1")]
    [InlineData("r=1,has,child,,AUFTRAG,1,ID,KUNDE_ID&i=1,1")]
    public void A_link_with_a_relation_filter_it_cannot_read_is_refused_as_a_whole(string parameters)
    {
        var read = TableLink.Parse("ferretsharp://open?v=3&s=APP&t=KUNDEN&" + parameters);

        Assert.Null(read.Link);
        Assert.NotEmpty(read.Error!);
    }

    [Fact]
    public void A_link_counts_its_conditions_towards_the_rows()
    {
        var conditions = string.Concat(Enumerable.Repeat("&h=1,1,STATUS,isNull", 50));

        Assert.Contains("50", TableLink.Parse("ferretsharp://open?v=3&s=APP&t=KUNDEN&r=1,has,child,,AUFTRAG,1,ID,KUNDE_ID" + conditions).Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void As_text_it_names_the_path_and_its_active_conditions()
    {
        Assert.Equal("hat keine AUFTRAG › LAGER.POSITION (MENGE > 5, ¬(NR in Liste 1; 2))", FilterText.Row(Whole));
        Assert.Equal("hat AUFTRAG", FilterText.Row(Filter(RelationMatch.Has, [Orders])));
    }
}
