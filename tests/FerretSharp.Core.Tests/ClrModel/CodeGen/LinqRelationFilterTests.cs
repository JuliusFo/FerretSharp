using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using Model = FerretSharp.Core.Tests.ClrModel.QueryCodeTests;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>Relation filters as LINQ (WP-80); that EF finds the grid's rows with it is tested against Oracle (<c>LinqRelationFilterTests</c> there).</summary>
public class LinqRelationFilterTests
{
    private static readonly ForeignKeyInfo[] Known = [Model.AuftragKunde, Model.AuftragBearbeiter, Model.PositionAuftrag, Model.PositionArtikel, Model.NotizAuftrag];

    private static async Task<(string Text, IReadOnlyList<string> Warnings)> BuildAsync(
        TableDetails table, RelationMatch match, (ForeignKeyInfo Relation, bool ToChild)[] path, FilterCondition[] conditions, IEnumerable<ForeignKeyInfo>? known = null,
        Func<EntityExport, EntityExport>? change = null, Func<EntityExport[], EntityExport[]>? changeAll = null, Func<TableRef, TableDetails?>? tables = null)
    {
        var mapping = await Model.MappingAsync(change is null ? changeAll : entities => [.. entities.Select(change)]);
        var graph = new RelationGraph(known ?? Known);
        var filter = FilterCondition.Over(new(match, [.. path.Select(p => RelationFilterStep.Of(p.Relation, p.ToChild, table.Table.Ref))], conditions));
        var linq = LinqFilter.Build(TablePresentation.Create(table, mapping, ClrNameDisplay.Beside), [filter], null,
            new LinqRelations(mapping, new(t => tables?.Invoke(t) ?? Model.Tables.GetValueOrDefault(t)), new(graph.ParentsOf, graph.ChildrenOf)));
        return (linq.Text, linq.Warnings);
    }

    private static FilterCondition Of(string column, FilterOperator op, params string[] values) => FilterCondition.Of(column, op, values);

    private static FilterCondition None(string column, FilterOperator op, params string[] values) => Of(column, op, values) with { Group = new(1, FilterGroupKind.None) };

    public static TheoryData<string, RelationMatch, string, FilterCondition[]> Cases => new()
    {
        { "positions", RelationMatch.Has, "x.Positionen.Any()", [] },
        { "positions", RelationMatch.HasNone, "!x.Positionen.Any(p => p.Menge > 5m)", [Of("MENGE", FilterOperator.Gt, "5")] },
        { "positions/article", RelationMatch.Has, "x.Positionen.Any(p => p.Artikel != null && p.Artikel.Name == \"Schraube\")", [Of("NAME", FilterOperator.Equals, "Schraube")] },
        { "positions/article", RelationMatch.HasNone, "!x.Positionen.Any(p => p.Artikel != null)", [] },
        // A required parent is there: no question for it; without conditions there is nothing else to ask.
        { "customer", RelationMatch.Has, "x.Kunde.Name == \"Meier\"", [Of("NAME", FilterOperator.Equals, "Meier")] },
        { "customer", RelationMatch.Has, "x.Kunde != null", [] },
        // Negated, a comparison with NULL has to be false: EF does not add that to "<".
        { "customer", RelationMatch.HasNone, "!(x.Kunde.Umsatz != null && x.Kunde.Umsatz < 5m)", [Of("UMSATZ", FilterOperator.Lt, "5")] },
        { "customer", RelationMatch.HasNone, "!(x.Kunde.Name != null && x.Kunde.Name == \"Meier\")", [Of("NAME", FilterOperator.Equals, "Meier")] },
        // "≠" and NOT hold for a row without a clerk in C#; in the grid there is no clerk to meet them.
        { "clerk", RelationMatch.Has, "x.Bearbeiter != null && x.Bearbeiter.Nr != 7", [Of("NR", FilterOperator.NotEquals, "7")] },
        { "clerk", RelationMatch.Has, "x.Bearbeiter != null && !(x.Bearbeiter.Name != null && x.Bearbeiter.Name == \"a\")", [None("NAME", FilterOperator.Equals, "a")] },
        { "clerk", RelationMatch.HasNone, "x.Bearbeiter == null", [] },
        { "customer/orders", RelationMatch.HasNone, "!x.Kunde.Auftraege.Any(a => a.Nr == 1)", [Of("NR", FilterOperator.Equals, "1")] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_path_becomes_navigations(string path, RelationMatch match, string expected, FilterCondition[] conditions)
    {
        (ForeignKeyInfo, bool)[] steps = path switch
        {
            "positions" => [(Model.PositionAuftrag, true)],
            "positions/article" => [(Model.PositionAuftrag, true), (Model.PositionArtikel, false)],
            "customer" => [(Model.AuftragKunde, false)],
            "clerk" => [(Model.AuftragBearbeiter, false)],
            _ => [(Model.AuftragKunde, false), (Model.AuftragKunde, true)],
        };

        var (text, warnings) = await BuildAsync(Model.Auftrag, match, steps, conditions);

        Assert.Empty(warnings);
        Assert.Equal($".Where(x => {expected})", text);
    }

    [Fact]
    public async Task A_path_the_model_has_no_navigation_for_stays_out_as_a_comment()
    {
        var (text, warnings) = await BuildAsync(Model.Auftrag, RelationMatch.Has, [(Model.NotizAuftrag, true)], []);

        Assert.StartsWith("// ", text, StringComparison.Ordinal);
        Assert.Contains("hat NOTIZ: das C#-Modell hat keine Navigation von AUFTRAG zu NOTIZ", Assert.Single(warnings), StringComparison.Ordinal);
    }

    /// <summary>Code review, 8: EF adds the discriminator of a derived type, the grid reads every row of the table.</summary>
    [Fact]
    public async Task A_step_to_a_derived_type_stays_out()
    {
        var (text, warnings) = await BuildAsync(Model.Auftrag, RelationMatch.HasNone, [(Model.PositionAuftrag, true)], [],
            change: e => e.Table == "POSITION" ? e with { BaseType = "Shop.Basis" } : e);

        Assert.StartsWith("// ", text, StringComparison.Ordinal);
        Assert.Contains("AuftragPosition ist im C#-Modell ein abgeleiteter Typ", Assert.Single(warnings), StringComparison.Ordinal);
    }

    /// <summary>
    /// Review since 3.84.0, B: a clerk with NULL in a column whose property is not nullable. "Has none" has only the
    /// member itself to ask, the relation filter has no guard for them.
    /// </summary>
    [Theory]
    [InlineData(RelationMatch.HasNone, "!(x.Bearbeiter != null && (object)x.Bearbeiter.Nr != null && x.Bearbeiter.Nr < 7)")]
    [InlineData(RelationMatch.Has, "x.Bearbeiter != null && x.Bearbeiter.Nr < 7")]
    public async Task Null_in_a_property_that_is_not_nullable_is_minded_behind_an_optional_parent(RelationMatch match, string expected)
    {
        var (text, warnings) = await BuildAsync(Model.Auftrag, match, [(Model.AuftragBearbeiter, false)], [Of("NR", FilterOperator.Lt, "7")],
            tables: t => t == Model.Mitarbeiter.Table.Ref ? Model.Mitarbeiter with { Columns = [.. Model.Mitarbeiter.Columns.Select(c => c with { Nullable = true })] } : null);

        Assert.Equal($".Where(x => {expected})", text);
        Assert.Empty(warnings);
    }

    /// <summary>
    /// Review since 3.84.0, C: a position with NULL is missing from the inner <c>Any</c> – for "has" the order is missing then, for
    /// "has none" it is one too many; the note said "missing" for both.
    /// </summary>
    [Theory]
    [InlineData(RelationMatch.Has, "die das Grid zeigt, fehlen")]
    [InlineData(RelationMatch.HasNone, "deshalb erscheinen Zeilen, die das Grid nicht zeigt")]
    public async Task The_note_on_null_says_which_way_the_rows_differ(RelationMatch match, string expected)
    {
        var (_, warnings) = await BuildAsync(Model.Auftrag, match, [(Model.PositionAuftrag, true)], [Of("MENGE", FilterOperator.NotEquals, "5")],
            change: e => e with { Properties = [.. e.Properties.Select(p => p with { Nullable = false })] });

        Assert.Contains(expected, Assert.Single(warnings), StringComparison.Ordinal);
    }

    /// <summary>
    /// A navigation only a derived type of the table has, up or down: the reason said the model has none. The query starts at the class
    /// that stands for the table.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_navigation_of_a_derived_type_is_named_as_one(bool toChild)
    {
        var (text, warnings) = await BuildAsync(Model.Auftrag, RelationMatch.Has, [toChild ? (Model.PositionAuftrag, true) : (Model.AuftragBearbeiter, false)], [], changeAll: entities =>
        [
            .. entities.Select(e => e.Name switch
            {
                "Shop.Auftrag" => e with { ForeignKeys = [] },
                "Shop.AuftragPosition" => e with { ForeignKeys = [e.ForeignKeys[0] with { PrincipalEntity = "Shop.Eilauftrag" }] },
                _ => e,
            }),
            entities[0] with { Name = "Shop.Eilauftrag", ClrType = "Shop.Eilauftrag", BaseType = "Shop.Auftrag", DbSet = null },
        ]);

        Assert.StartsWith("// ", text, StringComparison.Ordinal);
        Assert.Contains($"die Navigation {(toChild ? "Positionen" : "Bearbeiter")} hat im C#-Modell nur der abgeleitete Typ Eilauftrag, nicht Auftrag", Assert.Single(warnings), StringComparison.Ordinal);
    }

    /// <summary>EF joins a required parent INNER: "has no customer" would lose the orphan rows the grid shows, unless a constraint rules them out.</summary>
    [Theory]
    [InlineData(RelationMatch.HasNone, true)]
    [InlineData(RelationMatch.Has, false)]
    public async Task Without_an_enforced_constraint_only_the_negation_of_a_required_parent_stays_out(RelationMatch match, bool staysOut)
    {
        var known = Known.Select(r => r with { Enforced = false });

        var (text, warnings) = await BuildAsync(Model.Auftrag, match, [(Model.AuftragKunde, false)], [Of("NAME", FilterOperator.Equals, "Meier")], known);

        Assert.Equal(staysOut, text.StartsWith("// ", StringComparison.Ordinal));
        Assert.Equal(staysOut ? 1 : 0, warnings.Count);
    }

    [Fact]
    public async Task A_condition_without_a_property_keeps_the_whole_filter_out()
    {
        var (text, warnings) = await BuildAsync(Model.Kunde, RelationMatch.Has, [(Model.AuftragKunde, true)],
            [Of("NR", FilterOperator.Equals, "1"), Of("INTERN", FilterOperator.Equals, "1")]);

        Assert.DoesNotContain(".Where", text, StringComparison.Ordinal);
        Assert.Contains("INTERN", Assert.Single(warnings), StringComparison.Ordinal);
    }

    /// <summary>Two foreign keys to the same entity (delivery and invoice customer): the navigation of the filter's own is asked, not the first.</summary>
    [Fact]
    public async Task Of_two_navigations_to_an_entity_the_one_over_the_columns_of_the_relationship_is_taken()
    {
        var (text, _) = await BuildAsync(Model.Auftrag, RelationMatch.Has, [(Model.AuftragKunde, false)], [],
            change: e => e.Table == "AUFTRAG" ? e with { ForeignKeys = [new(["Nr"], "Shop.Kunde", ["Id"], "Rechnungskunde", "Rechnungen", false), .. e.ForeignKeys] } : e);

        Assert.Equal(".Where(x => x.Kunde != null)", text);
    }

    /// <summary>A child over a unique key is a reference: <c>Any()</c> on it does not compile.</summary>
    [Fact]
    public async Task A_one_to_one_child_is_asked_as_a_reference()
    {
        var (text, _) = await BuildAsync(Model.Auftrag, RelationMatch.Has, [(Model.PositionAuftrag, true)], [Of("MENGE", FilterOperator.Gt, "5")],
            change: e => e.Table == "POSITION" ? e with { ForeignKeys = [e.ForeignKeys[0] with { InverseNavigation = "Position", IsUnique = true }] } : e);

        Assert.Equal(".Where(x => x.Position != null && x.Position.Menge > 5m)", text);
    }
}
