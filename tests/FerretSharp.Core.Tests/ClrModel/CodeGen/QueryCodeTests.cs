using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using NSubstitute;

namespace FerretSharp.Core.Tests.ClrModel;

public class QueryCodeTests
{
    private const string Owner = "APP";

    private static ColumnInfo Col(string name, string type = "NUMBER", bool nullable = true) =>
        new(name, type, type == "VARCHAR2" ? 50 : null, false, type == "NUMBER" ? 10 : null, type == "NUMBER" ? 0 : null, nullable, false, null, 0);

    private static TableDetails Table(string name, string[] key, params ColumnInfo[] columns) =>
        new(new TableSummary(Owner, name, TableKind.Table), columns, key, [], false);

    internal static readonly TableDetails Auftrag = Table("AUFTRAG", ["ID"],
        Col("ID", nullable: false), Col("NR", nullable: false), Col("DATUM", "DATE"), Col("KUNDE_ID", nullable: false), Col("BEARBEITER_ID"),
        Col("GEAENDERT", "TIMESTAMP(6) WITH TIME ZONE"), Col("INTERN"));
    internal static readonly TableDetails Kunde = Table("KUNDE", ["ID"], Col("ID", nullable: false), Col("NAME", "VARCHAR2", nullable: false), Col("UMSATZ"));
    internal static readonly TableDetails Mitarbeiter = Table("MITARBEITER", ["ID"], Col("ID", nullable: false), Col("NR", nullable: false), Col("NAME", "VARCHAR2"));
    internal static readonly TableDetails Position = Table("POSITION", ["AUFTRAG_ID", "POS_NR"],
        Col("AUFTRAG_ID", nullable: false), Col("POS_NR", nullable: false), Col("MENGE"), Col("ARTIKEL_ID"));
    internal static readonly TableDetails Artikel = Table("ARTIKEL", ["ID"], Col("ID", nullable: false), Col("NAME", "VARCHAR2", nullable: false));
    internal static readonly TableDetails Notiz = Table("NOTIZ", ["ID"], Col("ID", nullable: false), Col("AUFTRAG_ID"));

    internal static readonly Dictionary<TableRef, TableDetails> Tables =
        new[] { Auftrag, Kunde, Mitarbeiter, Position, Artikel, Notiz }.ToDictionary(t => t.Table.Ref);

    private static ForeignKeyInfo Fk(string name, TableDetails from, string column, TableDetails to) =>
        new(name, from.Table.Ref, [column], to.Table.Ref, ["ID"], FkSource.Declared) { Enforced = true };

    internal static readonly ForeignKeyInfo AuftragKunde = Fk("FK_AUFTRAG_KUNDE", Auftrag, "KUNDE_ID", Kunde);
    internal static readonly ForeignKeyInfo AuftragBearbeiter = Fk("FK_AUFTRAG_BEARBEITER", Auftrag, "BEARBEITER_ID", Mitarbeiter);
    internal static readonly ForeignKeyInfo PositionAuftrag = Fk("FK_POSITION_AUFTRAG", Position, "AUFTRAG_ID", Auftrag);
    internal static readonly ForeignKeyInfo PositionArtikel = Fk("FK_POSITION_ARTIKEL", Position, "ARTIKEL_ID", Artikel);
    internal static readonly ForeignKeyInfo NotizAuftrag = Fk("FK_NOTIZ_AUFTRAG", Notiz, "AUFTRAG_ID", Auftrag);

    private static readonly RelationGraph Graph = new([AuftragKunde, AuftragBearbeiter, PositionAuftrag, PositionArtikel, NotizAuftrag]);

    private static PropertyExport Property(string name, string type, string column, bool nullable = false) =>
        new(name, type, nullable, false, column, null, null, null, false, null);

    private static ForeignKeyExport Key(string property, string principal, string? navigation, string? inverse) =>
        new([property], principal, ["Id"], navigation, inverse, false);

    /// <summary>The model: every table but NOTIZ has an entity; POSITION → ARTIKEL has no inverse navigation.</summary>
    /// <param name="change">Changes the entities first (WP-98: navigations taken away, a second entity on a table).</param>
    internal static async Task<ClrModelMapping> MappingAsync(Func<EntityExport[], EntityExport[]>? change = null, string contextType = "Shop.Data.ShopContext")
    {
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<TableSummary>)[.. Tables.Values.Select(t => t.Table)]);
        reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<ForeignKeyInfo>)[]);
        reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)
            Tables.Values.ToDictionary(t => t.Table.Name, t => t.Columns));
        var schema = new SchemaCache(reader, Owner);
        await schema.LoadAsync(TestContext.Current.CancellationToken);

        EntityExport Entity(string name, string table, string? dbSet, PropertyExport[] properties, string[] key, ForeignKeyExport[] keys) =>
            new($"Shop.{name}", $"Shop.{name}", false, null, table, null, null, null, properties, key, keys, dbSet);

        var entities = new[]
        {
            Entity("Auftrag", "AUFTRAG", "Auftraege",
                [Property("Id", "int", "ID"), Property("Nr", "int", "NR"), Property("Datum", "DateTime", "DATUM", nullable: true),
                 Property("KundeId", "int", "KUNDE_ID"), Property("BearbeiterId", "int", "BEARBEITER_ID", nullable: true),
                 Property("Geaendert", "DateTimeOffset", "GEAENDERT", nullable: true)],
                ["Id"], [Key("KundeId", "Shop.Kunde", "Kunde", "Auftraege"), Key("BearbeiterId", "Shop.Mitarbeiter", "Bearbeiter", null)]),
            Entity("Kunde", "KUNDE", "Kunden", [Property("Id", "int", "ID"), Property("Name", "string", "NAME"), Property("Umsatz", "decimal", "UMSATZ", nullable: true)], ["Id"], []),
            Entity("Mitarbeiter", "MITARBEITER", null, [Property("Id", "int", "ID"), Property("Nr", "int", "NR"), Property("Name", "string", "NAME", nullable: true)], ["Id"], []),
            Entity("AuftragPosition", "POSITION", null,
                [Property("AuftragId", "int", "AUFTRAG_ID"), Property("PosNr", "int", "POS_NR"), Property("Menge", "decimal", "MENGE", nullable: true),
                 Property("ArtikelId", "int", "ARTIKEL_ID", nullable: true)],
                ["AuftragId", "PosNr"], [Key("AuftragId", "Shop.Auftrag", "Auftrag", "Positionen"), Key("ArtikelId", "Shop.Artikel", "Artikel", null)]),
            Entity("Artikel", "ARTIKEL", null, [Property("Id", "int", "ID"), Property("Name", "string", "NAME")], ["Id"], []),
        };
        return await ClrModelMapping.BuildAsync(
            new ModelExport(1, "8.0.0", contextType, "options", null, change?.Invoke(entities) ?? entities), schema, TestContext.Current.CancellationToken);
    }

    /// <summary>The entities with the navigations of the named entity's keys taken away (only the FK properties are left).</summary>
    private static EntityExport[] WithoutNavigations(EntityExport[] entities, string entity, bool navigation = true, bool inverse = true) =>
        [.. entities.Select(e => e.Name != $"Shop.{entity}" ? e : e with
        {
            ForeignKeys = [.. e.ForeignKeys.Select(k => k with { Navigation = navigation ? null : k.Navigation, InverseNavigation = inverse ? null : k.InverseNavigation })],
        })];

    private static QueryStep Up(ForeignKeyInfo relation) => new(RelationGraph.KeyOf(relation), false);

    private static QueryStep Down(ForeignKeyInfo relation) => new(RelationGraph.KeyOf(relation), true);

    private static QueryNodeState Columns(QueryNodeState node, params string[] columns) => node with { Columns = [.. columns.Select(c => new QueryColumn(c))] };

    private static async Task<QueryCode> BuildAsync(
        QueryDesignState state, QueryCodeOptions? options = null, Func<EntityExport[], EntityExport[]>? change = null, string contextType = "Shop.Data.ShopContext") =>
        QueryCodeBuilder.Build(QueryDesign.Resolve(Auftrag.Table.Ref, state, Graph), await MappingAsync(change, contextType), t => Tables[t],
            options ?? QueryCodeOptions.For("Auftrag"));

    /// <summary>The sample model without the navigations to the customer and the positions and from a position to its article.</summary>
    private static EntityExport[] NoNavigations(EntityExport[] entities) =>
        WithoutNavigations(WithoutNavigations(entities, "Auftrag", inverse: false), "AuftragPosition");

    private static readonly QueryStep[] PositionPath = [Down(PositionAuftrag)];
    private static readonly QueryStep[] ArtikelPath = [Down(PositionAuftrag), Up(PositionArtikel)];

    /// <summary>The root, a required and an optional parent, a chosen child with a filter, an order and its parent.</summary>
    private static QueryDesignState Sample() => QueryDesignState.Empty
        .Update([], n => Columns(n, "NR") with { Filters = [new QueryFilter(FilterCondition.Of("NR", FilterOperator.Gte, "1000"))] })
        .Add([], Up(AuftragKunde)).Update([Up(AuftragKunde)], n => Columns(n, "NAME"))
        .Add([], Up(AuftragBearbeiter)).Update([Up(AuftragBearbeiter)], n => Columns(n, "NR") with
        {
            Filters = [new QueryFilter(FilterCondition.Of("NAME", FilterOperator.StartsWith, "M"))],
        })
        .Add([], Down(PositionAuftrag)).Update(PositionPath, n => Columns(n, "MENGE") with
        {
            Filters = [new QueryFilter(FilterCondition.Of("MENGE", FilterOperator.Gt, "0"))],
            Sorts = [new SortSpec("MENGE", true)],
        })
        .Add(PositionPath, Up(PositionArtikel)).Update(ArtikelPath, n => Columns(n, "NAME"));

    [Fact]
    public async Task Writes_an_expression_per_value_a_helper_for_the_chosen_child_a_predicate_a_projection_and_the_dto()
    {
        var code = await BuildAsync(Sample());

        Assert.Equal(
            """
            using System.Linq.Expressions;
            using Microsoft.EntityFrameworkCore;
            using LinqKit;

            public static class AuftragQueries
            {
                private static readonly Expression<Func<Auftrag, AuftragPosition?>> FirstAuftragPosition = a =>
                    a.Positionen.Where(p => p.Menge > 0m).OrderByDescending(p => p.Menge).ThenBy(p => p.AuftragId).ThenBy(p => p.PosNr).FirstOrDefault();

                internal static readonly Expression<Func<Auftrag, string>> KundeName = a => a.Kunde.Name;

                internal static readonly Expression<Func<Auftrag, int?>> BearbeiterNr = a => (int?)a.Bearbeiter!.Nr;

                internal static readonly Expression<Func<Auftrag, decimal?>> FirstAuftragPositionMenge =
                    Linq.Expr((Auftrag a) => FirstAuftragPosition.Invoke(a)!.Menge).Expand();

                internal static readonly Expression<Func<Auftrag, string?>> FirstAuftragPositionArtikelName =
                    Linq.Expr((Auftrag a) => FirstAuftragPosition.Invoke(a)!.Artikel!.Name).Expand();

                public static readonly Expression<Func<Auftrag, bool>> Filter = a =>
                    a.Nr >= 1000
                    && a.Bearbeiter!.Name.ToUpper().StartsWith("M");

                public static readonly Expression<Func<Auftrag, AuftragRow>> Projection =
                    Linq.Expr((Auftrag a) => new AuftragRow
                    {
                        Nr = a.Nr,
                        KundeName = KundeName.Invoke(a),
                        BearbeiterNr = BearbeiterNr.Invoke(a),
                        FirstAuftragPositionMenge = FirstAuftragPositionMenge.Invoke(a),
                        FirstAuftragPositionArtikelName = FirstAuftragPositionArtikelName.Invoke(a),
                    }).Expand();
            }

            public sealed record AuftragRow
            {
                public int Nr { get; init; }

                public string KundeName { get; init; } = "";

                public int? BearbeiterNr { get; init; }

                public decimal? FirstAuftragPositionMenge { get; init; }

                public string? FirstAuftragPositionArtikelName { get; init; }
            }
            """.ReplaceLineEndings("\r\n"), code.Code);
        Assert.Equal("db.Auftraege\r\n    .Where(AuftragQueries.Filter)\r\n    .Select(AuftragQueries.Projection)", code.Usage);
        Assert.Empty(code.Notes);
    }

    [Fact]
    public async Task A_chosen_child_with_several_values_offers_the_query_that_reads_it_once()
    {
        var code = await BuildAsync(Sample());

        Assert.Equal(
            """
            db.Auftraege
                .Where(AuftragQueries.Filter)
                .SelectMany(a => a.Positionen.Where(p => p.Menge > 0m).OrderByDescending(p => p.Menge).ThenBy(p => p.AuftragId).ThenBy(p => p.PosNr).Take(1).DefaultIfEmpty(), (a, p) => new { a, p })
                .Select(x => new AuftragRow
                {
                    Nr = x.a.Nr,
                    KundeName = x.a.Kunde.Name,
                    BearbeiterNr = (int?)x.a.Bearbeiter!.Nr,
                    FirstAuftragPositionMenge = x.p!.Menge,
                    FirstAuftragPositionArtikelName = x.p!.Artikel!.Name,
                })
            """.ReplaceLineEndings("\r\n"), code.SingleRead);
    }

    [Fact]
    public async Task Conditions_as_parameters_make_the_predicate_a_method_and_the_console_declares_them()
    {
        var state = QueryDesignState.Empty.Update([], n => Columns(n, "NR") with
        {
            Filters =
            [
                new QueryFilter(FilterCondition.Of("DATUM", FilterOperator.Equals, "1.10.2026"), "tag"),
                new QueryFilter(FilterCondition.Of("NR", FilterOperator.Between, "1", "9"), "nr"),
            ],
        });

        var code = await BuildAsync(state);

        Assert.Contains(
            "public static Expression<Func<Auftrag, bool>> Filter(DateTime tag, int nrFrom, int nrTo) => a =>\r\n"
            + "        a.Datum >= tag.Date && a.Datum < tag.Date.AddDays(1)\r\n        && a.Nr >= nrFrom && a.Nr <= nrTo;", code.Code, StringComparison.Ordinal);
        Assert.Equal("DateTime tag = new DateTime(2026, 10, 1);\r\nint nrFrom = 1;\r\nint nrTo = 9;", code.Variables);
        Assert.Contains(".Where(AuftragQueries.Filter(tag, nrFrom, nrTo))", code.Usage, StringComparison.Ordinal);
        Assert.Null(code.SingleRead);
    }

    [Fact]
    public async Task Parameters_get_names_unique_in_the_code_and_a_list_takes_the_member_s_nullable_type()
    {
        // Review: a range on one column gave Filter(DateTime datum, DateTime datum) (CS0100), a parameter named as the
        // lambda's CS0136, and a list for an int? was an int[] without Contains for it (CS1929).
        var state = QueryDesignState.Empty.Update([], n => Columns(n, "NR") with
        {
            Filters =
            [
                new QueryFilter(FilterCondition.Of("DATUM", FilterOperator.Gte, "1.10.2026 08:00"), "datum"),
                new QueryFilter(FilterCondition.Of("DATUM", FilterOperator.Lt, "1.11.2026 08:00"), "datum"),
                new QueryFilter(FilterCondition.Of("NR", FilterOperator.Equals, "5"), "a"),
                new QueryFilter(FilterCondition.Of("BEARBEITER_ID", FilterOperator.In, "1", "2"), "Nr"),
            ],
        });

        var code = await BuildAsync(state);

        Assert.Contains(
            "Filter(DateTime datum, DateTime datum2, int a2, int?[] Nr2) => a =>\r\n"
            + "        a.Datum >= datum\r\n        && a.Datum < datum2\r\n        && a.Nr == a2\r\n        && Nr2.Contains(a.BearbeiterId);",
            code.Code, StringComparison.Ordinal);
        Assert.Equal(
            "DateTime datum = new DateTime(2026, 10, 1, 8, 0, 0);\r\nDateTime datum2 = new DateTime(2026, 11, 1, 8, 0, 0);\r\nint a2 = 5;\r\nint?[] Nr2 = new int?[] { 1, 2 };",
            code.Variables);
        Assert.Contains(".Where(AuftragQueries.Filter(datum, datum2, a2, Nr2))", code.Usage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_condition_left_there_is_no_filter_to_call_and_a_whole_day_on_a_date_time_offset_is_no_parameter()
    {
        // Review: the usage called AuftragQueries.Filter although every condition was left out (CS0117), and a day on a
        // DateTimeOffset compared the instant in C# but the whole day in SQL.
        var state = QueryDesignState.Empty.Update([], n => Columns(n, "NR") with
        {
            Filters =
            [
                new QueryFilter(FilterCondition.Of("INTERN", FilterOperator.Equals, "1")),
                new QueryFilter(FilterCondition.Of("GEAENDERT", FilterOperator.Equals, "1.10.2026"), "tag"),
            ],
        });

        using (UiCulture.Use("en"))
        {
            var code = await BuildAsync(state);

            Assert.DoesNotContain("Filter", code.Code, StringComparison.Ordinal);
            Assert.Equal("db.Auftraege\r\n    .Select(AuftragQueries.Projection)", code.Usage);
            Assert.Contains(code.Notes, n => n.Contains("A date without time cannot be a parameter here", StringComparison.Ordinal));
            Assert.Equal(2, code.Notes.Count);
        }
    }

    [Fact]
    public async Task Keywords_names_of_the_class_or_dto_and_invalid_parameter_or_namespace_names_are_caught()
    {
        var state = QueryDesignState.Empty.Update([], n => n with
        {
            Columns = [new QueryColumn("NR", "AuftragRow"), new QueryColumn("DATUM", "class")],
            Filters = [new QueryFilter(FilterCondition.Of("NR", FilterOperator.Equals, "5"), "nicht gültig")],
        });

        using (UiCulture.Use("en"))
        {
            var code = await BuildAsync(state, QueryCodeOptions.For("Auftrag") with { Namespace = "Shop.1x" });

            Assert.Contains("    AuftragRow2 = a.Nr,", code.Code, StringComparison.Ordinal); // CS0542 as a member of AuftragRow
            Assert.Contains("    Datum = a.Datum,", code.Code, StringComparison.Ordinal);
            Assert.Contains("Filter = a =>\r\n        a.Nr == 5;", code.Code, StringComparison.Ordinal);
            Assert.DoesNotContain("namespace", code.Code, StringComparison.Ordinal);
            Assert.Equal(
            [
                "“class” is not a C# name – Datum is used instead.",
                "AUFTRAG: “nicht gültig” is not a C# name – the condition takes its value instead of a parameter.",
                "Namespace “Shop.1x” is not a C# namespace – left out.",
            ], code.Notes);
        }
    }

    [Fact]
    public async Task Without_linqkit_every_value_stands_in_the_projection_as_a_whole_path()
    {
        var code = await BuildAsync(Sample(), QueryCodeOptions.For("Auftrag") with { LinqKit = false, WithDto = false });

        Assert.DoesNotContain("Invoke", code.Code, StringComparison.Ordinal);
        Assert.DoesNotContain("record AuftragRow", code.Code, StringComparison.Ordinal);
        Assert.Contains(
            "FirstAuftragPositionArtikelName = a.Positionen.Where(p => p.Menge > 0m).OrderByDescending(p => p.Menge).ThenBy(p => p.AuftragId).ThenBy(p => p.PosNr).FirstOrDefault()!.Artikel!.Name,",
            code.Code, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_template_replaces_the_projection_with_the_project_s_own_mapping_but_the_console_keeps_it()
    {
        var template = new QueryLineTemplate(
            "public static readonly Mapping<{Entity}, {Dto}> All = new MappingBuilder<{Entity}, {Dto}>()", ".Bind({Expression}, d => d.{Property})", "    .Build();");

        var code = await BuildAsync(Sample(), QueryCodeOptions.For("Auftrag") with { Template = template });

        Assert.Contains(
            """
                public static readonly Mapping<Auftrag, AuftragRow> All = new MappingBuilder<Auftrag, AuftragRow>()
                    .Bind(a => a.Nr, d => d.Nr)
                    .Bind(KundeName, d => d.KundeName)
            """.ReplaceLineEndings("\r\n"), code.Code, StringComparison.Ordinal);
        Assert.DoesNotContain("Projection", code.Code, StringComparison.Ordinal);
        Assert.Contains("Projection =", code.Script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_navigations_parents_and_the_chosen_child_read_through_the_context_which_the_members_take()
    {
        using (UiCulture.Use("en"))
        {
            var code = await BuildAsync(Sample(), change: NoNavigations);

            // Kunde and Bearbeiter as parents, the position as chosen child and its article as a parent below it – all without
            // navigation; a value of a parent may be null now (string?), and the article reads from the child's expression.
            Assert.Equal(
                """
                using System.Linq.Expressions;
                using Microsoft.EntityFrameworkCore;
                using LinqKit;
                using Shop.Data;

                public static class AuftragQueries
                {
                    private static Expression<Func<Auftrag, AuftragPosition?>> FirstAuftragPosition(ShopContext db) => a =>
                        db.Set<AuftragPosition>().Where(p => p.AuftragId == a.Id && p.Menge > 0m).OrderByDescending(p => p.Menge).ThenBy(p => p.AuftragId).ThenBy(p => p.PosNr).FirstOrDefault();

                    internal static Expression<Func<Auftrag, string?>> KundeName(ShopContext db) => a => db.Kunden.Where(k => k.Id == a.KundeId).FirstOrDefault()!.Name;

                    internal static Expression<Func<Auftrag, int?>> BearbeiterNr(ShopContext db) => a => (int?)db.Set<Mitarbeiter>().Where(m => m.Id == a.BearbeiterId).FirstOrDefault()!.Nr;

                    internal static Expression<Func<Auftrag, decimal?>> FirstAuftragPositionMenge(ShopContext db) =>
                        Linq.Expr((Auftrag a) => FirstAuftragPosition(db).Invoke(a)!.Menge).Expand();

                    internal static Expression<Func<Auftrag, string?>> FirstAuftragPositionArtikelName(ShopContext db) =>
                        Linq.Expr((Auftrag a) => db.Set<Artikel>().Where(a2 => a2.Id == FirstAuftragPosition(db).Invoke(a)!.ArtikelId).FirstOrDefault()!.Name).Expand();

                    public static Expression<Func<Auftrag, bool>> Filter(ShopContext db) => a =>
                        a.Nr >= 1000
                        && db.Set<Mitarbeiter>().Where(m => m.Id == a.BearbeiterId).FirstOrDefault()!.Name.ToUpper().StartsWith("M");

                    public static Expression<Func<Auftrag, AuftragRow>> Projection(ShopContext db) =>
                        Linq.Expr((Auftrag a) => new AuftragRow
                        {
                            Nr = a.Nr,
                            KundeName = KundeName(db).Invoke(a),
                            BearbeiterNr = BearbeiterNr(db).Invoke(a),
                            FirstAuftragPositionMenge = FirstAuftragPositionMenge(db).Invoke(a),
                            FirstAuftragPositionArtikelName = FirstAuftragPositionArtikelName(db).Invoke(a),
                        }).Expand();
                }

                public sealed record AuftragRow
                {
                    public int Nr { get; init; }

                    public string? KundeName { get; init; }

                    public int? BearbeiterNr { get; init; }

                    public decimal? FirstAuftragPositionMenge { get; init; }

                    public string? FirstAuftragPositionArtikelName { get; init; }
                }
                """.ReplaceLineEndings("\r\n"), code.Code);
            Assert.Equal("db.Auftraege\r\n    .Where(AuftragQueries.Filter(db))\r\n    .Select(AuftragQueries.Projection(db))", code.Usage);
            Assert.Equal(
            [
                "AUFTRAG → KUNDE: relationship FK_AUFTRAG_KUNDE has no navigation in the C# model – read through db.Kunden.",
                "AUFTRAG → MITARBEITER: relationship FK_AUFTRAG_BEARBEITER has no navigation in the C# model – read through db.Set<Mitarbeiter>().",
                "AUFTRAG → POSITION: relationship FK_POSITION_AUFTRAG has no navigation in the C# model – read through db.Set<AuftragPosition>().",
                "AUFTRAG → POSITION → ARTIKEL: relationship FK_POSITION_ARTIKEL has no navigation in the C# model – read through db.Set<Artikel>().",
            ], code.Joins);
            Assert.Empty(code.Notes);
        }
    }

    /// <summary>An entity that begins with X: the query that reads each child once wrote <c>x.x.Nr</c>.</summary>
    [Fact]
    public async Task The_range_of_the_query_that_reads_a_child_once_is_not_named_like_the_root()
    {
        var code = await BuildAsync(Sample(), change: entities => [.. entities.Select(e => e.Name == "Shop.Auftrag" ? e with { ClrType = "Shop.Xauftrag" } : e)]);

        Assert.Contains("    .SelectMany(x => x.Positionen.Where(", code.SingleRead, StringComparison.Ordinal);
        Assert.Contains(".DefaultIfEmpty(), (x, p) => new { x, p })\r\n    .Select(row => new AuftragRow\r\n    {\r\n        Nr = row.x.Nr,\r\n", code.SingleRead, StringComparison.Ordinal);
        Assert.DoesNotContain("x.x.", code.SingleRead, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_navigations_the_query_that_reads_the_child_once_and_the_paths_without_linqkit_read_through_the_context()
    {
        var code = await BuildAsync(Sample(), change: NoNavigations);
        var plain = await BuildAsync(Sample(), QueryCodeOptions.For("Auftrag") with { LinqKit = false }, NoNavigations);

        Assert.Equal(
            """
            db.Auftraege
                .Where(AuftragQueries.Filter(db))
                .SelectMany(a => db.Set<AuftragPosition>().Where(p => p.AuftragId == a.Id && p.Menge > 0m).OrderByDescending(p => p.Menge).ThenBy(p => p.AuftragId).ThenBy(p => p.PosNr).Take(1).DefaultIfEmpty(), (a, p) => new { a, p })
                .Select(x => new AuftragRow
                {
                    Nr = x.a.Nr,
                    KundeName = db.Kunden.Where(k => k.Id == x.a.KundeId).FirstOrDefault()!.Name,
                    BearbeiterNr = (int?)db.Set<Mitarbeiter>().Where(m => m.Id == x.a.BearbeiterId).FirstOrDefault()!.Nr,
                    FirstAuftragPositionMenge = x.p!.Menge,
                    FirstAuftragPositionArtikelName = db.Set<Artikel>().Where(a2 => a2.Id == x.p!.ArtikelId).FirstOrDefault()!.Name,
                })
            """.ReplaceLineEndings("\r\n"), code.SingleRead);
        Assert.Contains(
            "public static Expression<Func<Auftrag, AuftragRow>> Projection(ShopContext db) => a => new AuftragRow\r\n",
            plain.Code, StringComparison.Ordinal);
        Assert.Contains(
            "FirstAuftragPositionArtikelName = db.Set<Artikel>().Where(a2 => a2.Id == db.Set<AuftragPosition>().Where(p => p.AuftragId == a.Id && p.Menge > 0m)"
            + ".OrderByDescending(p => p.Menge).ThenBy(p => p.AuftragId).ThenBy(p => p.PosNr).FirstOrDefault()!.ArtikelId).FirstOrDefault()!.Name,",
            plain.Code, StringComparison.Ordinal);
        Assert.StartsWith("using System.Linq.Expressions;\r\nusing Microsoft.EntityFrameworkCore;\r\nusing Shop.Data;\r\n\r\n#nullable enable", plain.Script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_a_parameter_the_context_comes_first_a_parameter_named_db_gives_way_and_steps_with_navigation_stay_as_they_are()
    {
        // Only the customer has no navigation: the article keeps its path through the position, and only what reads the
        // customer takes the context.
        var state = QueryDesignState.Empty
            .Update([], n => Columns(n, "NR") with { Filters = [new QueryFilter(FilterCondition.Of("NR", FilterOperator.Equals, "5"), "db")] })
            .Add([], Up(AuftragKunde)).Update([Up(AuftragKunde)], n => Columns(n, "NAME") with
            {
                Filters = [new QueryFilter(FilterCondition.Of("UMSATZ", FilterOperator.Gt, "0"))],
            })
            .Add([], Up(AuftragBearbeiter)).Update([Up(AuftragBearbeiter)], n => Columns(n, "NR"));

        var code = await BuildAsync(state, change: e =>
        [
            .. e.Select(x => x.Name != "Shop.Auftrag" ? x : x with { ForeignKeys = [x.ForeignKeys[0] with { Navigation = null }, x.ForeignKeys[1]] }),
        ]);

        Assert.Contains(
            "public static Expression<Func<Auftrag, bool>> Filter(ShopContext db, int db2) => a =>\r\n"
            + "        a.Nr == db2\r\n        && db.Kunden.Where(k => k.Id == a.KundeId).FirstOrDefault()!.Umsatz > 0m;",
            code.Code, StringComparison.Ordinal);
        Assert.Contains("internal static readonly Expression<Func<Auftrag, int?>> BearbeiterNr = a => (int?)a.Bearbeiter!.Nr;", code.Code, StringComparison.Ordinal);
        Assert.Contains(".Where(AuftragQueries.Filter(db, db2))", code.Usage, StringComparison.Ordinal);
        Assert.Equal("int db2 = 5;", code.Variables);
    }

    /// <summary>
    /// Review WP-98: the usage and the console always have the context as db, so a parameter named so gives way also
    /// without a step through the context; a step without navigation that nothing reads is no subquery and no info.
    /// </summary>
    [Theory]
    [InlineData("none")] // only the root (before: the parameter stayed db)
    [InlineData("unread")] // with the customer, which has no navigation and nothing read (before: an info, and db reserved)
    [InlineData("condition without c#")] // its only condition has no C# form (second pass: an info without db in the code)
    public async Task A_parameter_named_db_gives_way_without_a_step_through_the_context_and_an_unread_step_is_no_info(string step)
    {
        var state = QueryDesignState.Empty
            .Update([], n => Columns(n, "NR") with { Filters = [new QueryFilter(FilterCondition.Of("NR", FilterOperator.Equals, "5"), "db")] });
        state = step == "none" ? state : state.Add([], Up(AuftragKunde)).Update([Up(AuftragKunde)], n => step == "unread" ? n : n with
        {
            Filters = [new QueryFilter(FilterCondition.Of("UMSATZ", FilterOperator.Gt, "0"))],
        });

        var code = await BuildAsync(state, change: e =>
        [
            .. WithoutNavigations(e, "Auftrag", inverse: false)
                .Select(x => x.Name == "Shop.Kunde" ? x with { Properties = [.. x.Properties.Where(p => p.Name != "Umsatz")] } : x),
        ]);

        Assert.Contains("public static Expression<Func<Auftrag, bool>> Filter(int db2) => a =>", code.Code, StringComparison.Ordinal);
        Assert.Equal("int db2 = 5;", code.Variables);
        Assert.DoesNotContain("ShopContext", code.Code, StringComparison.Ordinal);
        Assert.Empty(code.Joins);
    }

    /// <summary>
    /// Review WP-98: a chosen child over a unique key has a reference navigation, not a set – it reads through the context,
    /// and the info says why; an owned type has no set to read from, and the note says so.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_child_with_only_a_reference_navigation_and_an_owned_one_say_why(bool owned)
    {
        var state = QueryDesignState.Empty.Update([], n => Columns(n, "NR"))
            .Add([], Down(PositionAuftrag)).Update(PositionPath, n => Columns(n, "MENGE"));

        using (UiCulture.Use("en"))
        {
            var code = await BuildAsync(state, change: e =>
            [
                .. e.Select(x => x.Name != "Shop.AuftragPosition" ? x : owned
                    ? WithoutNavigations([x], "AuftragPosition")[0] with { IsOwned = true }
                    : x with { ForeignKeys = [.. x.ForeignKeys.Select(k => k with { IsUnique = k.InverseNavigation is not null })] }),
            ]);

            string[] owns = ["AUFTRAG → POSITION: relationship FK_POSITION_AUFTRAG has no navigation, and AuftragPosition is an owned type without a set of its own – only in the SQL."];
            string[] reads = ["AUFTRAG → POSITION: relationship FK_POSITION_AUFTRAG has only the reference navigation Positionen in the C# model, no set to choose the first row from – read through db.Set<AuftragPosition>()."];
            Assert.Equal(owned ? owns : [], code.Notes);
            Assert.Equal(owned ? [] : reads, code.Joins);
        }
    }

    /// <summary>
    /// Review WP-98: the context type comes from the model – a model file is foreign input, and its check lets spaces through
    /// (generic types): <c>static Firma.Helpers.Ctx</c> would give <c>using static Firma.Helpers;</c>. Only dotted names
    /// go into the code, a nested type as <c>Outer.Inner</c>.
    /// </summary>
    [Theory]
    [InlineData("static Shop.Util.Helpers.Ctx", false)]
    [InlineData("Shop.Data.ShopContext<int>", false)]
    [InlineData("Shop.Data.Outer+ShopContext", true)]
    public async Task Steps_through_the_context_need_a_context_type_that_is_a_c_sharp_name(string contextType, bool valid)
    {
        var state = QueryDesignState.Empty.Update([], n => Columns(n, "NR"))
            .Add([], Up(AuftragKunde)).Update([Up(AuftragKunde)], n => Columns(n, "NAME"));

        using (UiCulture.Use("en"))
        {
            var code = await BuildAsync(state, change: e => WithoutNavigations(e, "Auftrag", inverse: false), contextType: contextType);

            if (valid)
            {
                Assert.Contains("using Shop.Data;", code.Code, StringComparison.Ordinal);
                Assert.Contains("Projection(Outer.ShopContext db)", code.Code, StringComparison.Ordinal);
                Assert.Empty(code.Notes);
            }
            else
            {
                Assert.Equal([$"AUFTRAG → KUNDE: relationship FK_AUFTRAG_KUNDE has no navigation, and the context type {contextType} is no C# name to read through – only in the SQL."], code.Notes);
                Assert.DoesNotContain("using Shop", code.Code, StringComparison.Ordinal);
                Assert.Empty(code.Joins);
            }
        }
    }

    /// <summary>A step without navigation over two columns compares both: over the first alone it read another parent's row.</summary>
    [Fact]
    public async Task A_step_through_the_context_compares_every_column_of_the_relationship()
    {
        var relation = new ForeignKeyInfo("FK_AUFTRAG_POSITION", Auftrag.Table.Ref, ["KUNDE_ID", "NR"], Position.Table.Ref, ["AUFTRAG_ID", "POS_NR"], FkSource.Declared);
        var state = QueryDesignState.Empty.Add([], Up(relation)).Update([Up(relation)], n => Columns(n, "MENGE"));

        var code = QueryCodeBuilder.Build(QueryDesign.Resolve(Auftrag.Table.Ref, state, new RelationGraph([relation])), await MappingAsync(), t => Tables[t], QueryCodeOptions.For("Auftrag"));

        Assert.Contains(".Where(p => p.AuftragId == a.KundeId && p.PosNr == a.Nr).FirstOrDefault()", code.Code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("string", "int")]
    [InlineData("double", "decimal")] // no == between them (CS0019, review WP-98)
    [InlineData("long", "ulong")] // ambiguous (CS0034, review WP-98)
    public async Task Without_navigation_a_key_column_without_property_or_of_another_type_leaves_the_step_out_with_a_note(string keyType, string foreignKeyType)
    {
        var state = QueryDesignState.Empty.Update([], n => Columns(n, "NR"))
            .Add([], Up(AuftragKunde)).Update([Up(AuftragKunde)], n => Columns(n, "NAME"))
            .Add([], Up(AuftragBearbeiter)).Update([Up(AuftragBearbeiter)], n => Columns(n, "NR"));

        using (UiCulture.Use("en"))
        {
            var code = await BuildAsync(state, change: e =>
            [
                .. WithoutNavigations(e, "Auftrag", inverse: false).Select(x => x.Name switch
                {
                    "Shop.Kunde" => x with { Properties = [.. x.Properties.Where(p => p.Name != "Id")] },
                    "Shop.Mitarbeiter" => x with { Properties = [.. x.Properties.Select(p => p.Name == "Id" ? p with { ClrType = keyType } : p)] },
                    "Shop.Auftrag" => x with { Properties = [.. x.Properties.Select(p => p.Name == "BearbeiterId" ? p with { ClrType = foreignKeyType } : p)] },
                    _ => x,
                }),
            ]);

            Assert.Equal(
            [
                "AUFTRAG → KUNDE: relationship FK_AUFTRAG_KUNDE has no navigation, and column ID has no property to compare instead – only in the SQL.",
                $"AUFTRAG → MITARBEITER: relationship FK_AUFTRAG_BEARBEITER has no navigation, and Id ({keyType}) and BearbeiterId ({foreignKeyType}) do not compare in C# – only in the SQL.",
            ], code.Notes);
            Assert.Empty(code.Joins);
            Assert.DoesNotContain("db", code.Code, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)] // two entities on KUNDE, the navigation leads to the second (before: compared with the first only)
    [InlineData(true)] // two keys over KUNDE_ID to the same entity, only the second has the navigation (before: the first won)
    public async Task The_navigation_is_found_on_any_entity_of_the_table_and_on_the_key_that_has_one(bool sameEntity)
    {
        var state = QueryDesignState.Empty.Update([], n => Columns(n, "NR"))
            .Add([], Up(AuftragKunde)).Update([Up(AuftragKunde)], n => Columns(n, "NAME"));

        var code = await BuildAsync(state, change: e =>
        [
            .. e.Select(x => x.Name != "Shop.Auftrag" ? x : x with
            {
                ForeignKeys = [Key("KundeId", "Shop.Kunde", null, null), Key("KundeId", sameEntity ? "Shop.Kunde" : "Shop.KundeSicht", "Sicht", null), x.ForeignKeys[1]],
            }),
            e.Single(x => x.Name == "Shop.Kunde") with { Name = "Shop.KundeSicht", ClrType = "Shop.KundeSicht", DbSet = null },
        ]);

        Assert.Contains("internal static readonly Expression<Func<Auftrag, string>> SichtName = a => a.Sicht.Name;", code.Code, StringComparison.Ordinal);
        Assert.Empty(code.Joins);
        Assert.Empty(code.Notes);
    }

    [Fact]
    public async Task What_has_no_c_sharp_form_stays_out_with_a_note_and_names_are_checked()
    {
        var state = QueryDesignState.Empty.Update([], n => n with { Columns = [new QueryColumn("NR", "nicht gültig!")] })
            .Add([], Down(NotizAuftrag)).Update([Down(NotizAuftrag)], n => Columns(n, "ID"));

        using (UiCulture.Use("en"))
        {
            var code = await BuildAsync(state, QueryCodeOptions.For("Auftrag") with { ClassName = "1x" });

            Assert.Contains("public static class AuftragQueries", code.Code, StringComparison.Ordinal);
            Assert.Contains("    Nr = a.Nr,", code.Code, StringComparison.Ordinal);
            Assert.Equal(
            [
                "“1x” is not a C# name – AuftragQueries is used instead.",
                "AUFTRAG → NOTIZ: no entity of the C# model – only in the SQL.",
                "“nicht gültig!” is not a C# name – Nr is used instead.",
            ], code.Notes);
        }
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD3 (measured): EF joins a required navigation INNER. Without a constraint that guarantees
    /// the parent the SQL joins LEFT and shows the order without its customer, the C# leaves it out – a note says so, only
    /// where the step is read, and not behind an optional parent (EF joins LEFT from there on).
    /// </summary>
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task A_required_parent_no_constraint_guarantees_is_named(bool enforced, bool read, bool named)
    {
        var graph = new RelationGraph([AuftragKunde with { Enforced = enforced }]);
        var state = QueryDesignState.Empty.Update([], n => Columns(n, "NR"))
            .Add([], Up(AuftragKunde)).Update([Up(AuftragKunde)], n => read ? Columns(n, "NAME") : n);

        using (UiCulture.Use("en"))
        {
            var code = QueryCodeBuilder.Build(QueryDesign.Resolve(Auftrag.Table.Ref, state, graph), await MappingAsync(), t => Tables[t], QueryCodeOptions.For("Auftrag"));

            Assert.Equal(named
                ? ["AUFTRAG → KUNDE: Kunde is required in the C# model, but no enabled and validated constraint guarantees it – EF leaves out rows without Kunde, which the SQL shows."]
                : [], code.Notes);
        }
    }

    /// <summary>Deep review 3.84.0 code-write, GD6: an order by a column without property fell away unsaid – the C# chose another child than the SQL.</summary>
    [Fact]
    public async Task An_order_the_c_sharp_code_cannot_have_is_named()
    {
        var state = QueryDesignState.Empty.Add([], Down(PositionAuftrag))
            .Update(PositionPath, n => Columns(n, "MENGE") with { Sorts = [new SortSpec("ARTIKEL_ID", true), new SortSpec("MENGE", false), new SortSpec("POS_NR", true)] });

        using (UiCulture.Use("en"))
        {
            var code = await BuildAsync(state, change: e =>
                [.. e.Select(x => x.Name != "Shop.AuftragPosition" ? x : x with { Properties = [.. x.Properties.Where(p => p.Name != "ArtikelId")], ForeignKeys = [x.ForeignKeys[0]] })]);

            Assert.Contains(".OrderBy(p => p.Menge).ThenByDescending(p => p.PosNr).ThenBy(p => p.AuftragId)", code.Code, StringComparison.Ordinal);
            Assert.Equal(["AUFTRAG → POSITION: column ARTIKEL_ID of the order has no property – the C# code may choose another row than the SQL."], code.Notes);
        }
    }

    /// <summary>Deep review 3.84.0 code-write, GD18: a parameter named as the lambda of a step through the context does not compile (CS0136).</summary>
    [Fact]
    public async Task A_parameter_gives_way_to_the_lambda_of_a_step_through_the_context()
    {
        var state = QueryDesignState.Empty
            .Update([], n => Columns(n, "NR") with { Filters = [new QueryFilter(FilterCondition.Of("NR", FilterOperator.Equals, "5"), "k")] })
            .Add([], Up(AuftragKunde)).Update([Up(AuftragKunde)], n => n with { Filters = [new QueryFilter(FilterCondition.Of("UMSATZ", FilterOperator.Gt, "0"))] });

        var code = await BuildAsync(state, change: NoNavigations);

        Assert.Contains(
            "Filter(ShopContext db, int k2) => a =>\r\n        a.Nr == k2\r\n        && db.Kunden.Where(k => k.Id == a.KundeId).FirstOrDefault()!.Umsatz > 0m;",
            code.Code, StringComparison.Ordinal);
    }

    /// <summary>GD18: the model has <c>@event</c> as <c>event</c> – as a value of the root it is a name of its own and needs the <c>@</c> everywhere.</summary>
    [Fact]
    public async Task A_value_named_by_a_keyword_gets_its_at()
    {
        var state = QueryDesignState.Empty.Update([], n => Columns(n, "NR"));

        var code = await BuildAsync(state, change: e =>
            [.. e.Select(x => x.Name != "Shop.Auftrag" ? x : x with { Properties = [.. x.Properties.Select(p => p.Name == "Nr" ? p with { Name = "event" } : p)] })]);

        Assert.Contains("    @event = a.@event,", code.Code, StringComparison.Ordinal);
        Assert.Contains("public int @event { get; init; }", code.Code, StringComparison.Ordinal);
    }

    /// <summary>Deep review 3.84.0 code-write, GG4: a placeholder in a condition's value was filled in like one of the template – another literal.</summary>
    [Fact]
    public async Task A_placeholder_in_a_value_is_no_placeholder()
    {
        var state = QueryDesignState.Empty.Add([], Up(AuftragKunde)).Add([Up(AuftragKunde)], Down(AuftragKunde))
            .Update([Up(AuftragKunde), Down(AuftragKunde)], n => Columns(n, "NR"));
        state = state.Add([Up(AuftragKunde), Down(AuftragKunde)], Up(AuftragBearbeiter)).Update([Up(AuftragKunde), Down(AuftragKunde), Up(AuftragBearbeiter)],
            n => n with { Filters = [new QueryFilter(FilterCondition.Of("NAME", FilterOperator.Equals, "a{Property}b"))] });

        var code = await BuildAsync(state, QueryCodeOptions.For("Auftrag") with
        {
            LinqKit = false, Template = new QueryLineTemplate("Map<{Entity}, {Dto}>()", ".Bind({Expression}, d => d.{Property})", ".Build();"),
        });

        Assert.Contains("== \"a{Property}b\"", code.Code, StringComparison.Ordinal);
        Assert.Contains(", d => d.FirstAuftragNr)", code.Code.Replace("KundeFirst", "First", StringComparison.Ordinal), StringComparison.Ordinal);
    }
}
