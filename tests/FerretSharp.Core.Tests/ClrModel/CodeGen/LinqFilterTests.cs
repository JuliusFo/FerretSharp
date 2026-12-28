using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NSubstitute;

namespace FerretSharp.Core.Tests.ClrModel;

public sealed class LinqFilterTests
{
    private static async Task<string> WhereAsync(params FilterCondition[] filters) =>
        LinqFilter.Build(await CodeGenerationModel.PresentationAsync(), filters).Text;

    [Fact]
    public async Task Filters_become_a_where_over_properties_with_the_grids_semantics()
    {
        var code = await WhereAsync(
            FilterCondition.Of("NAME", FilterOperator.Contains, "Meier"),
            FilterCondition.Of("ERSTELLT_AM", FilterOperator.Equals, "01.10.2026"),
            FilterCondition.Of("KUNDENART", FilterOperator.Equals, "2"),
            FilterCondition.Of("GESPERRT", FilterOperator.Equals, "N"));

        Assert.Equal(
            ".Where(x => x.Name.ToUpper().Contains(\"MEIER\")\r\n" +
            "         && x.ErstelltAm >= new DateTime(2026, 10, 1) && x.ErstelltAm < new DateTime(2026, 10, 2)\r\n" +
            "         && x.Kundenart == Kundenart.Gewerbe\r\n" +
            "         && !x.Gesperrt)",
            code);
    }

    [Theory]
    [InlineData("KUNDE_ID", FilterOperator.NotEquals, new[] { "4711" }, "x.KundeId != 4711")]
    [InlineData("KUNDE_ID", FilterOperator.Between, new[] { "1", "1000" }, "x.KundeId >= 1 && x.KundeId <= 1000")]
    [InlineData("UMSATZ", FilterOperator.Gt, new[] { "1.234,5" }, "x.Umsatz > 1234.5m")]
    [InlineData("UMSATZ", FilterOperator.IsNull, new string[0], "x.Umsatz == null")]
    [InlineData("NAME", FilterOperator.Equals, new[] { "Meier" }, "x.Name == \"Meier\"")]
    [InlineData("NAME", FilterOperator.StartsWith, new[] { "me" }, "x.Name.ToUpper().StartsWith(\"ME\")")]
    [InlineData("NAME", FilterOperator.Between, new[] { "A", "M" }, "string.Compare(x.Name, \"A\") >= 0 && string.Compare(x.Name, \"M\") <= 0")]
    [InlineData("NAME", FilterOperator.In, new[] { "A", "B" }, "new string[] { \"A\", \"B\" }.Contains(x.Name)")]
    [InlineData("KUNDENART", FilterOperator.In, new[] { "1", "3" }, "new Kundenart[] { Kundenart.Privat, Kundenart.Behoerde }.Contains(x.Kundenart)")]
    [InlineData("STATUS", FilterOperator.NotEquals, new[] { "AKTIV" }, "x.Status != KundeStatus.Aktiv")]
    [InlineData("GESPERRT", FilterOperator.NotEquals, new[] { "N" }, "x.Gesperrt")]
    [InlineData("GEPRUEFT", FilterOperator.Equals, new[] { "J" }, "x.Geprueft == true")]
    [InlineData("ERSTELLT_AM", FilterOperator.Equals, new[] { "2026-10-01 08:30" }, "x.ErstelltAm == new DateTime(2026, 10, 1, 8, 30, 0)")]
    [InlineData("ERSTELLT_AM", FilterOperator.Lte, new[] { "01.10.2026" }, "x.ErstelltAm < new DateTime(2026, 10, 2)")]
    [InlineData("ERSTELLT_AM", FilterOperator.Gt, new[] { "01.10.2026" }, "x.ErstelltAm >= new DateTime(2026, 10, 2)")]
    [InlineData("ERSTELLT_AM", FilterOperator.NotEquals, new[] { "01.10.2026" }, "(x.ErstelltAm < new DateTime(2026, 10, 1) || x.ErstelltAm >= new DateTime(2026, 10, 2))")]
    [InlineData("ERSTELLT_AM", FilterOperator.Between, new[] { "01.10.2026", "31.10.2026" }, "x.ErstelltAm >= new DateTime(2026, 10, 1) && x.ErstelltAm < new DateTime(2026, 11, 1)")]
    [InlineData("ERSTELLT_AM", FilterOperator.In, new[] { "01.10.2026", "2026-10-03 12:00" }, "((x.ErstelltAm >= new DateTime(2026, 10, 1) && x.ErstelltAm < new DateTime(2026, 10, 2)) || x.ErstelltAm == new DateTime(2026, 10, 3, 12, 0, 0))")]
    [InlineData("MANDANT_ID", FilterOperator.Equals, new[] { "3" }, "EF.Property<int?>(x, \"MandantId\") == 3")]
    [InlineData("EXTERN_ID", FilterOperator.Equals, new[] { "5BAD8F0FCBD99F46A16570867728950E" }, "x.ExternId == new Guid(\"0f8fad5b-d9cb-469f-a165-70867728950e\")")]
    public async Task Each_operator(string column, FilterOperator op, string[] values, string expected) =>
        Assert.Equal($".Where(x => {expected})", await WhereAsync(new FilterCondition(column, op, values)));

    /// <summary>
    /// WP-85 (review 3.31.0, A33): a filter on TIMESTAMP WITH TIME ZONE takes an offset – an instant as DateTimeOffset, a
    /// date with one the whole day in that offset; without one the local time zone applies as before.
    /// </summary>
    [Theory]
    [InlineData(FilterOperator.Equals, "2026-03-15 23:30 +05:00", "x.Beginn == new DateTimeOffset(2026, 3, 15, 23, 30, 0, TimeSpan.FromHours(5))")]
    [InlineData(FilterOperator.Gt, "15.03.2026 Z", "x.Beginn >= new DateTimeOffset(2026, 3, 16, 0, 0, 0, TimeSpan.Zero)")]
    [InlineData(FilterOperator.Equals, "2026-03-15 -05:30",
        "x.Beginn >= new DateTimeOffset(2026, 3, 15, 0, 0, 0, new TimeSpan(-5, -30, 0)) && x.Beginn < new DateTimeOffset(2026, 3, 16, 0, 0, 0, new TimeSpan(-5, -30, 0))")]
    public async Task A_time_with_time_zone_is_compared_with_the_offset_typed(FilterOperator op, string value, string expected)
    {
        var presentation = TablePresentation.Create(CodeGenerationModel.Termine, await CodeGenerationModel.MappingAsync(), ClrNameDisplay.Beside);

        Assert.Equal($".Where(x => {expected})", LinqFilter.Build(presentation, [FilterCondition.Of("BEGINN", op, value)]).Text);
    }

    /// <summary>
    /// A condition as a parameter (WP-69) has the ranges of the literal (<see cref="DateRange"/>, review 3.76.0 structure,
    /// A17): a date without time means the whole day of the value passed in.
    /// </summary>
    [Theory]
    [InlineData(FilterOperator.Equals, new[] { "2026-10-01 08:30" }, "x.ErstelltAm == p")]
    [InlineData(FilterOperator.Gt, new[] { "01.10.2026" }, "x.ErstelltAm >= p.Date.AddDays(1)")]
    [InlineData(FilterOperator.Gte, new[] { "01.10.2026" }, "x.ErstelltAm >= p.Date")]
    [InlineData(FilterOperator.Lt, new[] { "01.10.2026" }, "x.ErstelltAm < p.Date")]
    [InlineData(FilterOperator.Lte, new[] { "01.10.2026" }, "x.ErstelltAm < p.Date.AddDays(1)")]
    [InlineData(FilterOperator.NotEquals, new[] { "01.10.2026" }, "(x.ErstelltAm < p.Date || x.ErstelltAm >= p.Date.AddDays(1))")]
    [InlineData(FilterOperator.Between, new[] { "01.10.2026", "31.10.2026" }, "x.ErstelltAm >= pFrom && x.ErstelltAm < pTo.Date.AddDays(1)")]
    [InlineData(FilterOperator.Between, new[] { "01.10.2026 08:00", "31.10.2026 18:00" }, "x.ErstelltAm >= pFrom && x.ErstelltAm <= pTo")]
    public async Task A_date_as_parameter_covers_the_days_the_literal_covers(FilterOperator op, string[] values, string expected)
    {
        var terms = LinqFilter.Terms(await CodeGenerationModel.PresentationAsync(), [new FilterCondition("ERSTELLT_AM", op, values)],
            property => LinqFilter.Member("x", property), null, ["p"]);

        Assert.Equal(expected, Assert.Single(terms.Conditions));
    }

    /// <summary>
    /// Review 3.76.0 structure, B4: "ends with" on a CHAR column compares without the padding in C# too, as the grid's
    /// <c>RTRIM</c> does – 'XAB  ' ends with AB; "starts with" needs no trim.
    /// </summary>
    [Theory]
    [InlineData(FilterOperator.EndsWith, false, "x.Name.TrimEnd().ToUpper().EndsWith(\"AB\")")]
    [InlineData(FilterOperator.EndsWith, true, "x.Name.TrimEnd().ToUpper().EndsWith(p.ToUpper())")]
    [InlineData(FilterOperator.StartsWith, false, "x.Name.ToUpper().StartsWith(\"AB\")")]
    public async Task Ends_with_on_a_char_column_leaves_out_the_padding(FilterOperator op, bool asParameter, string expected)
    {
        IReadOnlyList<ColumnInfo> columns = [.. CodeGenerationModel.Kunden.Columns.Select(c => c.Name == "NAME" ? c with { DataType = "CHAR" } : c)];
        var presentation = TablePresentation.Create(
            CodeGenerationModel.Kunden with { Columns = columns }, await CodeGenerationModel.MappingAsync(kunden: columns), ClrNameDisplay.Beside);

        var terms = LinqFilter.Terms(presentation, [FilterCondition.Of("NAME", op, "ab")], property => LinqFilter.Member("x", property), null,
            [asParameter ? "p" : null]);

        Assert.Equal(expected, Assert.Single(terms.Conditions));
    }

    /// <summary>
    /// Review 3.83.0, A3: "31.12.9999" (valid without end) has no day after it – the filter threw. The same ranges as the
    /// grid's SQL (<c>QueryBuilderTests</c>); as a parameter it would need an end for any other value.
    /// </summary>
    [Theory]
    [InlineData(FilterOperator.Equals, "x.ErstelltAm >= new DateTime(9999, 12, 31)")]
    [InlineData(FilterOperator.NotEquals, "x.ErstelltAm < new DateTime(9999, 12, 31)")]
    [InlineData(FilterOperator.Gt, "false")]
    [InlineData(FilterOperator.Gte, "x.ErstelltAm >= new DateTime(9999, 12, 31)")]
    [InlineData(FilterOperator.Lt, "x.ErstelltAm < new DateTime(9999, 12, 31)")]
    [InlineData(FilterOperator.Lte, "true")]
    [InlineData(FilterOperator.In, "x.ErstelltAm >= new DateTime(9999, 12, 31)")]
    public async Task The_last_day_has_no_day_after_it(FilterOperator op, string expected)
    {
        var presentation = await CodeGenerationModel.PresentationAsync();
        LinqTerms Terms(string? parameter) => LinqFilter.Terms(
            presentation, [FilterCondition.Of("ERSTELLT_AM", op, "31.12.9999")], property => LinqFilter.Member("x", property), null, [parameter]);

        Assert.Equal(expected, Assert.Single(Terms(null).Conditions));
        Assert.Contains("„als Parameter“ abwählen", Assert.Single(Terms("p").Skipped), StringComparison.Ordinal);
    }

    /// <summary>Review 3.83.0, A1: a value from the database with a line break ended the comment, its rest was code in the LINQ console.</summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public async Task A_line_break_in_a_skipped_filter_does_not_end_the_comment(string lineBreak)
    {
        var result = LinqFilter.Build(await CodeGenerationModel.PresentationAsync(),
            [FilterCondition.Of("LEGACY_CODE", FilterOperator.Equals, $"x{lineBreak}Evil();")], "db.Kunden");

        Assert.Equal("// Nicht übernommen: LEGACY_CODE = x Evil();: keine Property\r\ndb.Kunden", result.Text);
    }

    [Fact]
    public async Task Untranslatable_filters_stay_as_comments_disabled_ones_are_ignored()
    {
        var result = LinqFilter.Build(await CodeGenerationModel.PresentationAsync(),
        [
            FilterCondition.Of("LEGACY_CODE", FilterOperator.Equals, "X1"),
            FilterCondition.Of("STATUS", FilterOperator.Equals, "WEG"),
            FilterCondition.Of("KUNDENART", FilterOperator.Contains, "2"),
            FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "4711"),
            FilterCondition.Of("NAME", FilterOperator.Equals, "aus") with { Enabled = false },
            new FilterCondition("KUNDE_ID", FilterOperator.Equals, []), // a workspace edited by hand (code review WP-113)
            new FilterCondition("UMSATZ", FilterOperator.Between, ["1"]),
        ]);

        Assert.Equal(
            "// Nicht übernommen: LEGACY_CODE = X1: keine Property\r\n" +
            "// Nicht übernommen: STATUS = WEG: 'WEG' ist kein Wert von KundeStatus\r\n" +
            "// Nicht übernommen: KUNDENART enthält 2: „enthält“ nur für string-Properties (Kundenart)\r\n" +
            "// Nicht übernommen: KUNDE_ID =: Wert fehlt.\r\n" +
            "// Nicht übernommen: UMSATZ zwischen 1: Zwei Werte nötig (von … bis).\r\n" +
            ".Where(x => x.KundeId == 4711)",
            result.Text);
        Assert.Equal(1, result.Rows);
        Assert.Equal(5, result.Warnings.Count);
    }

    [Fact]
    public async Task Filter_groups_become_or_and_not_with_the_grids_meaning()
    {
        var any = new FilterGroup(1, FilterGroupKind.Any);
        var none = new FilterGroup(2, FilterGroupKind.None);
        var code = await WhereAsync(
            FilterCondition.Of("KUNDE_ID", FilterOperator.Gt, "1"),
            FilterCondition.Of("NAME", FilterOperator.StartsWith, "me") with { Group = any },
            FilterCondition.Of("ERSTELLT_AM", FilterOperator.Equals, "01.10.2026") with { Group = any },
            FilterCondition.Of("ERSTELLT_AM", FilterOperator.NotEquals, "01.10.2026") with { Group = any },
            FilterCondition.Of("KUNDENART", FilterOperator.Equals, "2") with { Group = none });

        Assert.Equal(
            ".Where(x => x.KundeId > 1\r\n" +
            "         && (x.Name.ToUpper().StartsWith(\"ME\")" +
            " || (x.ErstelltAm >= new DateTime(2026, 10, 1) && x.ErstelltAm < new DateTime(2026, 10, 2))" +
            " || (x.ErstelltAm < new DateTime(2026, 10, 1) || x.ErstelltAm >= new DateTime(2026, 10, 2)))\r\n" +
            "         && !(x.Kundenart == Kundenart.Gewerbe))",
            code);
    }

    [Fact]
    public async Task In_a_not_group_nullable_members_are_guarded_so_ef_keeps_their_null_rows()
    {
        // EF Core turns !(x.Umsatz > 1) into NOT ("Umsatz" > 1), which drops the NULL rows the grid keeps; with the guard
        // it writes "Umsatz" IS NULL OR "Umsatz" <= 1. "≠" needs none: EF and the grid count NULL as "not equal".
        var none = new FilterGroup(1, FilterGroupKind.None);
        var code = await WhereAsync(
            FilterCondition.Of("UMSATZ", FilterOperator.Gt, "1") with { Group = none },
            FilterCondition.Of("NAME", FilterOperator.NotEquals, "x") with { Group = none },
            FilterCondition.Of("NAME", FilterOperator.Contains, "a") with { Group = none });

        Assert.Equal(
            ".Where(x => !((x.Umsatz != null && x.Umsatz > 1m) || x.Name != \"x\" || (x.Name != null && x.Name.ToUpper().Contains(\"A\"))))",
            code);
        Assert.Equal(".Where(x => x.Umsatz > 1m)", await WhereAsync(FilterCondition.Of("UMSATZ", FilterOperator.Gt, "1") with { Group = none with { Kind = FilterGroupKind.Any } }));
    }

    [Fact]
    public async Task A_group_with_a_row_without_csharp_form_stays_out_as_a_whole()
    {
        var any = new FilterGroup(1, FilterGroupKind.Any);
        var result = LinqFilter.Build(await CodeGenerationModel.PresentationAsync(),
        [
            FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "4711"),
            FilterCondition.Of("NAME", FilterOperator.Equals, "Meier") with { Group = any },
            FilterCondition.Of("LEGACY_CODE", FilterOperator.Equals, "X1") with { Group = any },
            FilterCondition.Of("NAME", FilterOperator.Equals, "aus") with { Group = new FilterGroup(2, FilterGroupKind.None, Enabled: false) },
        ]);

        Assert.Equal(
            "// Nicht übernommen: ODER-Gruppe (NAME = Meier | LEGACY_CODE = X1) – LEGACY_CODE = X1: keine Property\r\n" +
            ".Where(x => x.KundeId == 4711)",
            result.Text);
        Assert.Equal(1, result.Rows);
        Assert.Single(result.Warnings);
    }

    [Fact]
    public async Task With_a_source_it_is_a_query_for_the_console()
    {
        var presentation = await CodeGenerationModel.PresentationAsync();
        var filters = new[] { FilterCondition.Of("KUNDE_ID", FilterOperator.Gt, "1"), FilterCondition.Of("KUNDENART", FilterOperator.Equals, "1") };

        Assert.Equal("db.Kunden", LinqFilter.Source(presentation));
        Assert.Equal(
            "db.Kunden\r\n" +
            "    .Where(x => x.KundeId > 1\r\n" +
            "             && x.Kundenart == Kundenart.Privat)",
            LinqFilter.Build(presentation, filters, LinqFilter.Source(presentation)).Text);
        Assert.Equal("db.Kunden", LinqFilter.Build(presentation, [], "db.Kunden").Text);
        Assert.Equal("db.Set<Kunde>()", LinqFilter.Source(await CodeGenerationModel.PresentationAsync(dbSet: null)));
        Assert.Equal("db.Kunden", LinqFilter.Source(presentation.Entity!.Entity)); // the explorer menu knows only the entity (WP-70)
    }

    [Fact]
    public void Without_an_entity_there_is_nothing_to_generate() =>
        Assert.Equal(ClrModelText.NoEntity, LinqFilter.Unavailable(TablePresentation.Plain(CodeGenerationModel.Kunden))); // the reason, not any text (review 3.54.0, C9)

    /// <summary>
    /// Deep review 3.84.0 code-write, GD2: <c>==</c> binds tighter than <c>|</c> – <c>x.Rechte == A | B</c> does not compile
    /// (CS0019). In a list and as a parameter's value a combination needs no parentheses.
    /// </summary>
    [Theory]
    [InlineData(FilterOperator.Equals, new[] { "3" }, "x.Kundenart == (Kundenart.Privat | Kundenart.Gewerbe)")]
    [InlineData(FilterOperator.NotEquals, new[] { "3" }, "x.Kundenart != (Kundenart.Privat | Kundenart.Gewerbe)")]
    [InlineData(FilterOperator.Between, new[] { "1", "3" }, "x.Kundenart >= Kundenart.Privat && x.Kundenart <= (Kundenart.Privat | Kundenart.Gewerbe)")]
    [InlineData(FilterOperator.In, new[] { "1", "3" }, "new Kundenart[] { Kundenart.Privat, Kundenart.Privat | Kundenart.Gewerbe }.Contains(x.Kundenart)")]
    public async Task A_combination_of_flags_is_compared_in_parentheses(FilterOperator op, string[] values, string expected)
    {
        var mapping = await CodeGenerationModel.MappingAsync(kunde: e => e with
        {
            Properties = [.. e.Properties.Select(p => p.Name != "Kundenart" ? p : p with { IsFlagsEnum = true, Values = [.. p.Values!.Take(2)] })],
        });
        var presentation = TablePresentation.Create(CodeGenerationModel.Kunden, mapping, ClrNameDisplay.Beside);

        Assert.Equal($".Where(x => {expected})", LinqFilter.Build(presentation, [new FilterCondition("KUNDENART", op, values)]).Text);
    }

    /// <summary>GD2: a text holding " | " is no combination.</summary>
    [Fact]
    public async Task A_text_with_a_bar_stays_as_it_is() =>
        Assert.Equal(".Where(x => x.Name == \"A | B\")", await WhereAsync(FilterCondition.Of("NAME", FilterOperator.Equals, "A | B")));

    /// <summary>
    /// Deep review 3.84.0 code-write, GD4: over an optional parent every column may be NULL, whatever its property says – the SQL of
    /// the diagram keeps the row without a parent for "≠" and leaves it out for "=" and "≤ 31.12.9999". Measured with EF Core
    /// 8.0.34: <c>!a.Kunde!.Gesperrt</c> takes a converted bool's missing row in, a plain one's not; with == and != both are right.
    /// </summary>
    [Theory]
    [InlineData("ERSTELLT_AM", FilterOperator.NotEquals, "01.10.2026",
        "(a.Kunde!.ErstelltAm < new DateTime(2026, 10, 1) || a.Kunde!.ErstelltAm >= new DateTime(2026, 10, 2) || a.Kunde == null)")]
    [InlineData("ERSTELLT_AM", FilterOperator.NotEquals, "31.12.9999", "(a.Kunde!.ErstelltAm < new DateTime(9999, 12, 31) || a.Kunde == null)")]
    [InlineData("ERSTELLT_AM", FilterOperator.Lte, "31.12.9999", "a.Kunde != null")]
    [InlineData("GESPERRT", FilterOperator.NotEquals, "J", "a.Kunde!.Gesperrt != true")]
    [InlineData("GESPERRT", FilterOperator.NotEquals, "N", "a.Kunde!.Gesperrt != false")]
    [InlineData("GESPERRT", FilterOperator.Equals, "N", "a.Kunde!.Gesperrt == false")]
    [InlineData("GEPRUEFT", FilterOperator.NotEquals, "J", "a.Kunde!.Geprueft != true")]
    public async Task Over_an_optional_parent_a_condition_minds_the_row_without_one(string column, FilterOperator op, string value, string expected)
    {
        var terms = LinqFilter.Terms(await CodeGenerationModel.PresentationAsync(), [FilterCondition.Of(column, op, value)],
            property => LinqFilter.Member("a.Kunde!", property), "a.Kunde", null);

        Assert.Equal(expected, Assert.Single(terms.Conditions));
    }

    /// <summary>
    /// Review since 3.84.0, B: the parent is there and its column NULL, though the property is not nullable. The grid shows the row for
    /// NOT and "≠"; EF Core dropped it, as it adds no question for NULL to a negated comparison.
    /// </summary>
    [Theory]
    [InlineData("UMSATZ", FilterOperator.Lt, "5", true, "!((object)a.Kunde!.Umsatz != null && a.Kunde!.Umsatz < 5m)")]
    [InlineData("UMSATZ", FilterOperator.Equals, "5", true, "!((object)a.Kunde!.Umsatz != null && a.Kunde!.Umsatz == 5m)")] // without the cast: CS0472
    [InlineData("GEPRUEFT", FilterOperator.NotEquals, "J", false, "a.Kunde!.Geprueft != true")]
    [InlineData("UMSATZ", FilterOperator.Lt, "5", false, "a.Kunde!.Umsatz < 5m")]
    [InlineData("NAME", FilterOperator.Equals, "x", true, "!(a.Kunde!.Name != null && a.Kunde!.Name == \"x\")")]
    [InlineData("KUNDE_ID", FilterOperator.Lt, "5", true, "!(a.Kunde != null && a.Kunde!.KundeId < 5)")] // NOT NULL: only the parent may be missing
    public async Task Over_an_optional_parent_a_condition_minds_null_in_a_property_that_is_not_nullable(string column, FilterOperator op, string value, bool not, string expected)
    {
        var mapping = await CodeGenerationModel.MappingAsync(kunde: e => e with { Properties = [.. e.Properties.Select(p => p with { Nullable = false })] });
        var terms = LinqFilter.Terms(TablePresentation.Create(CodeGenerationModel.Kunden, mapping, ClrNameDisplay.Beside),
            [FilterCondition.Of(column, op, value) with { Group = not ? new FilterGroup(1, FilterGroupKind.None) : null }],
            property => LinqFilter.Member("a.Kunde!", property), "a.Kunde", null);

        Assert.Equal(expected, Assert.Single(terms.Conditions));
        Assert.Empty(terms.Notes);
    }

    /// <summary>
    /// Second pass of the code review, 1: a question for null on a value type that is not nullable is a warning (CS0472, CS8073) and with
    /// TreatWarningsAsErrors an error, bare as well as cast to <c>decimal?</c>. What is written compiles without one.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_question_for_null_compiles_without_a_warning(bool nullableReferences)
    {
        const string code = """
            using System;
            using System.Linq;
            using System.Linq.Expressions;
            public enum Kundenart { Privat = 1, Gewerbe, Behoerde }
            public class Kunde
            {
                public string Name { get; set; } = "";
                public DateTime ErstelltAm { get; set; }
                public decimal Umsatz { get; set; }
                public bool Gesperrt { get; set; }
                public Kundenart Kundenart { get; set; }
                public Guid ExternId { get; set; }
            }
            public class Auftrag { public Kunde Kunde { get; set; } = null!; }
            public static class Query { public static readonly Expression<Func<Auftrag, bool>>[] Where = [
            {0}
            ]; }
            """;
        var mapping = await CodeGenerationModel.MappingAsync(kunde: e => e with { Properties = [.. e.Properties.Select(p => p with { Nullable = false })] });
        var table = CodeGenerationModel.Kunden with { Columns = [.. CodeGenerationModel.Kunden.Columns.Select(c => c with { Nullable = true })] };
        FilterCondition Not(string column, FilterOperator op, string value) => FilterCondition.Of(column, op, value) with { Group = new FilterGroup(1, FilterGroupKind.None) };
        FilterCondition[] filters =
        [
            Not("UMSATZ", FilterOperator.Lt, "5"), Not("GESPERRT", FilterOperator.Equals, "J"), Not("KUNDENART", FilterOperator.Equals, "1"), Not("NAME", FilterOperator.Equals, "x"),
            FilterCondition.Of("ERSTELLT_AM", FilterOperator.NotEquals, "01.10.2026"),
            .. new[] { "UMSATZ", "GESPERRT", "KUNDENART", "NAME", "ERSTELLT_AM", "EXTERN_ID" }.SelectMany(c => new[] { new FilterCondition(c, FilterOperator.IsNull, []), new FilterCondition(c, FilterOperator.IsNotNull, []) }),
        ];
        var conditions = filters.Select(f => Assert.Single(LinqFilter.Terms(TablePresentation.Create(table, mapping, ClrNameDisplay.Beside), [f],
            property => LinqFilter.Member("a.Kunde!", property), "a.Kunde", null).Conditions)).ToList();

        // All in one compilation, each in a line of its own: one for each took ten seconds (review 3.86.0, C12).
        List<string> written = ["(decimal?)a.Kunde!.Umsatz != null", .. conditions];
        Assert.DoesNotContain(written, w => w.Contains('\n', StringComparison.Ordinal));
        var text = code.Replace("{0}", string.Join('\n', written.Select(w => $"a => {w},")), StringComparison.Ordinal);
        var firstLine = text[..text.IndexOf("a => ", StringComparison.Ordinal)].Count(ch => ch == '\n');
        var warnings = CSharpCompilation.Create("Query", [CSharpSyntaxTree.ParseText(text, cancellationToken: TestContext.Current.CancellationToken)],
                ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p)),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: nullableReferences ? NullableContextOptions.Enable : NullableContextOptions.Disable))
            .GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning)
            .Select(d => (d.Id, Line: d.Location.GetLineSpan().StartLinePosition.Line - firstLine)).ToList();

        Assert.Contains(("CS0472", 0), warnings); // the compiler is asked, and it does warn
        FerretSharp.Testing.Findings.AssertNone([.. warnings.Where(w => w.Line != 0).Select(w => $"{w.Id}: {written.ElementAtOrDefault(w.Line) ?? "elsewhere"}")]);
    }

    /// <summary>GD4: the same as a parameter.</summary>
    [Fact]
    public async Task Over_an_optional_parent_a_day_as_parameter_keeps_the_row_without_one()
    {
        var terms = LinqFilter.Terms(await CodeGenerationModel.PresentationAsync(), [FilterCondition.Of("ERSTELLT_AM", FilterOperator.NotEquals, "01.10.2026")],
            property => LinqFilter.Member("a.Kunde!", property), "a.Kunde", ["tag"]);

        Assert.Equal("(a.Kunde!.ErstelltAm < tag.Date || a.Kunde!.ErstelltAm >= tag.Date.AddDays(1) || a.Kunde == null)", Assert.Single(terms.Conditions));
    }

    /// <summary>KUNDEN as the database has it, with a property that is not nullable on the nullable UMSATZ.</summary>
    private static async Task<ExportText> DriftedAsync(params FilterCondition[] filters)
    {
        var mapping = await CodeGenerationModel.MappingAsync(kunde: e => e with
        {
            Properties = [.. e.Properties.Select(p => p.Name != "Umsatz" ? p : p with { Nullable = false })],
        });
        return LinqFilter.Build(TablePresentation.Create(CodeGenerationModel.Kunden, mapping, ClrNameDisplay.Beside), filters);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD5: the column allows NULL, the property does not. EF Core 8 takes the model's word for it
    /// (measured): <c>== null</c> becomes <c>0 = 1</c>, <c>!= null</c> disappears – both stay out, visibly.
    /// </summary>
    [Theory]
    [InlineData(FilterOperator.IsNull, "UMSATZ ist NULL")]
    [InlineData(FilterOperator.IsNotNull, "UMSATZ ist nicht NULL")]
    public async Task Is_null_on_a_property_that_is_not_nullable_stays_out(FilterOperator op, string row)
    {
        var result = await DriftedAsync(new FilterCondition("UMSATZ", op, []), FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "1"));

        Assert.Equal(
            $"// Nicht übernommen: {row}: Umsatz ist im C#-Modell nicht nullbar, EF fragt die Spalte nicht nach NULL\r\n.Where(x => x.KundeId == 1)", result.Text);
        Assert.Single(result.Warnings);
    }

    /// <summary>GD5: "≠" and a NOT group keep the condition, but say that the rows with NULL are missing; other conditions lose none.</summary>
    [Theory]
    [InlineData(FilterOperator.NotEquals, null, true)]
    [InlineData(FilterOperator.Gt, null, false)]
    [InlineData(FilterOperator.NotEquals, FilterGroupKind.Any, true)]
    [InlineData(FilterOperator.Gt, FilterGroupKind.None, true)]
    [InlineData(FilterOperator.NotEquals, FilterGroupKind.None, false)]
    public async Task Rows_with_null_that_ef_leaves_out_are_named(FilterOperator op, FilterGroupKind? group, bool named)
    {
        var filter = FilterCondition.Of("UMSATZ", op, "5") with { Group = group is { } kind ? new FilterGroup(1, kind) : null };

        var result = await DriftedAsync(filter);

        Assert.Contains(".Where(x => ", result.Text, StringComparison.Ordinal);
        Assert.Equal(1, result.Rows);
        Assert.Equal(named, result.Text.StartsWith("// UMSATZ ", StringComparison.Ordinal));
        Assert.Equal(named, result.Warnings.SingleOrDefault()?.Contains("die Zeilen mit NULL", StringComparison.Ordinal) == true);
    }

    /// <summary>GD5: EF knows that a derived type's column in a shared table, or one behind an optional parent, may be NULL.</summary>
    [Fact]
    public async Task What_ef_takes_for_nullable_is_asked_for_null()
    {
        var mapping = await CodeGenerationModel.MappingAsync(kunde: e => e with
        {
            Properties = [.. e.Properties.Select(p => p.Name != "Umsatz" ? p : p with { Nullable = false, ColumnNullable = true })],
        });
        var isNull = new FilterCondition("UMSATZ", FilterOperator.IsNull, []);

        Assert.Equal(".Where(x => (object)x.Umsatz == null)",
            LinqFilter.Build(TablePresentation.Create(CodeGenerationModel.Kunden, mapping, ClrNameDisplay.Beside), [isNull]).Text);
        Assert.Equal("(object)a.Kunde!.ErstelltAm == null", Assert.Single(LinqFilter.Terms(await CodeGenerationModel.PresentationAsync(),
            [isNull with { Column = "ERSTELLT_AM" }], p => LinqFilter.Member("a.Kunde!", p), "a.Kunde", null).Conditions));
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD-V1 (measured): EF binds a string parameter as NVARCHAR2, and Oracle compares that without
    /// padding the shorter side – <c>x.Code == code</c> found no 'AB   ' in a CHAR(5), the literal does. A list goes into the SQL as literals.
    /// </summary>
    [Theory]
    [InlineData(FilterOperator.Equals, new[] { "ab" }, "x.Name.TrimEnd() == p.TrimEnd()")]
    [InlineData(FilterOperator.NotEquals, new[] { "ab" }, "x.Name.TrimEnd() != p.TrimEnd()")]
    [InlineData(FilterOperator.Lte, new[] { "ab" }, "string.Compare(x.Name.TrimEnd(), p.TrimEnd()) <= 0")]
    [InlineData(FilterOperator.Between, new[] { "a", "b" }, "string.Compare(x.Name.TrimEnd(), pFrom.TrimEnd()) >= 0 && string.Compare(x.Name.TrimEnd(), pTo.TrimEnd()) <= 0")]
    [InlineData(FilterOperator.In, new[] { "a", "b" }, "p.Contains(x.Name)")]
    public async Task A_parameter_on_a_char_column_is_compared_without_the_padding(FilterOperator op, string[] values, string expected)
    {
        var terms = LinqFilter.Terms(await CharNameAsync(), [new FilterCondition("NAME", op, values)], property => LinqFilter.Member("x", property), null, ["p"]);

        Assert.Equal(expected, Assert.Single(terms.Conditions));
    }

    /// <summary>GD-V1: a text of blanks only has nothing left without them, and an enum's text cannot be trimmed: no parameter then.</summary>
    [Fact]
    public async Task What_cannot_be_compared_without_the_padding_is_no_parameter()
    {
        LinqTerms Terms(TablePresentation presentation, string column, string value) =>
            LinqFilter.Terms(presentation, [FilterCondition.Of(column, FilterOperator.Equals, value)], property => LinqFilter.Member("x", property), null, ["p"]);
        var presentation = await CharNameAsync("STATUS");

        Assert.Contains("CHAR", Assert.Single(Terms(await CharNameAsync(), "NAME", " ").Skipped), StringComparison.Ordinal);
        Assert.Contains("CHAR", Assert.Single(Terms(presentation, "STATUS", "AKTIV").Skipped), StringComparison.Ordinal);
        Assert.Equal("x.Gesperrt == p", Assert.Single(Terms(presentation, "GESPERRT", "J").Conditions)); // 'J' fills its CHAR(1)
    }

    /// <summary>The customers with one text column as CHAR.</summary>
    private static async Task<TablePresentation> CharNameAsync(string column = "NAME")
    {
        IReadOnlyList<ColumnInfo> columns = [.. CodeGenerationModel.Kunden.Columns.Select(c => c.Name == column ? c with { DataType = "CHAR" } : c)];
        return TablePresentation.Create(
            CodeGenerationModel.Kunden with { Columns = columns }, await CodeGenerationModel.MappingAsync(kunden: columns), ClrNameDisplay.Beside);
    }
}
