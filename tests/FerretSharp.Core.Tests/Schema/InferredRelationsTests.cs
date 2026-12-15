using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Schema;

/// <summary>WP-87: relationships inferred from a column named like the single-column key of exactly one other table.</summary>
public sealed class InferredRelationsTests
{
    private const string Owner = "APP";
    private static readonly TableRef Auftrag = new(Owner, "AUFTRAG");
    private static readonly TableRef SdKunde = new(Owner, "SDKUNDE");
    private static readonly TableRef Artikel = new(Owner, "ARTIKEL");
    private static readonly TableRef VAuftrag = new(Owner, "V_AUFTRAG");

    private static readonly List<TableSummary> Tables =
    [
        new(Owner, "ARTIKEL", TableKind.Table), new(Owner, "AUFTRAG", TableKind.Table), new(Owner, "SDKUNDE", TableKind.Table),
        new(Owner, "V_AUFTRAG", TableKind.View),
    ];

    private static readonly Dictionary<TableRef, IReadOnlyList<string>> Keys = new()
    {
        [SdKunde] = ["SDKUNDE_ID"],
        [Auftrag] = ["AUFTRAG_ID"],
        [Artikel] = ["ARTIKEL_NR", "VARIANTE"], // two columns: no key name to infer from
    };

    private static readonly List<KeyNamedColumn> Columns =
    [
        new(Auftrag, "AUFTRAG_ID"), new(Auftrag, "SDKUNDE_ID"), new(SdKunde, "SDKUNDE_ID"), new(VAuftrag, "SDKUNDE_ID"), new(VAuftrag, "AUFTRAG_ID"),
    ];

    private static IReadOnlyList<ForeignKeyInfo> Infer(
        IReadOnlyList<TableSummary>? tables = null, IReadOnlyDictionary<TableRef, IReadOnlyList<string>>? keys = null,
        IReadOnlyList<KeyNamedColumn>? columns = null, IEnumerable<ForeignKeyInfo>? known = null, IReadOnlySet<TableRef>? audit = null) =>
        InferredRelations.Infer(Owner, tables ?? Tables, keys ?? Keys, columns ?? Columns, known ?? [], audit ?? new HashSet<TableRef>());

    private static string Text(ForeignKeyInfo fk) => $"{fk.From.Name}.{string.Join(",", fk.FromColumns)} → {fk.To.Name}.{string.Join(",", fk.ToColumns)}";

    [Fact]
    public void A_column_named_like_the_key_of_one_other_table_refers_to_it_from_tables_and_views()
    {
        var inferred = Infer();

        Assert.Equal(
            ["AUFTRAG.SDKUNDE_ID → SDKUNDE.SDKUNDE_ID", "V_AUFTRAG.SDKUNDE_ID → SDKUNDE.SDKUNDE_ID", "V_AUFTRAG.AUFTRAG_ID → AUFTRAG.AUFTRAG_ID"],
            inferred.Select(Text));
        Assert.All(inferred, fk => Assert.True(fk.IsInferred));
        Assert.All(inferred, fk => Assert.Equal((FkSource.Convention, (AuditRelation?)null), (fk.Source, fk.Audit)));
    }

    [Fact]
    public void A_key_name_two_tables_share_says_nothing()
    {
        // A 1:1 extension with its base table's key name: which one AUFTRAG.SDKUNDE_ID means is not clear.
        var extension = new TableRef(Owner, "SDKUNDE_EXT");
        var keys = new Dictionary<TableRef, IReadOnlyList<string>>(Keys) { [extension] = ["SDKUNDE_ID"] };

        var inferred = Infer([.. Tables, new(Owner, "SDKUNDE_EXT", TableKind.Table)], keys, [.. Columns, new(extension, "SDKUNDE_ID")]);

        Assert.DoesNotContain(inferred, fk => fk.To == SdKunde || fk.To == extension);
    }

    [Fact]
    public void A_column_some_other_source_relates_already_gets_nothing_even_to_another_table()
    {
        var model = new ForeignKeyInfo("Auftrag.Kunde", Auftrag, ["SDKUNDE_ID"], Artikel, ["ARTIKEL_NR"], FkSource.ClrModel);
        var declared = new ForeignKeyInfo("FK_V", VAuftrag, ["SDKUNDE_ID", "X"], SdKunde, ["SDKUNDE_ID", "Y"], FkSource.Declared);

        var inferred = Infer(known: [model, declared]);

        Assert.Equal(["V_AUFTRAG.AUFTRAG_ID → AUFTRAG.AUFTRAG_ID"], inferred.Select(Text));
    }

    [Fact]
    public void Only_tables_are_targets_and_only_own_objects_take_part()
    {
        var view = new TableRef(Owner, "V_KUNDE");
        var other = new TableRef("OTHER", "BESTELLUNG");
        var keys = new Dictionary<TableRef, IReadOnlyList<string>>(Keys) { [view] = ["V_KUNDE_ID"], [other] = ["BESTELLUNG_ID"] };
        List<TableSummary> tables =
        [
            .. Tables, new(Owner, "V_KUNDE", TableKind.View), new("OTHER", "BESTELLUNG", TableKind.Table, new SynonymInfo(Owner, "BESTELLUNG")),
            new("OTHER", "LIEFERUNG", TableKind.Table, new SynonymInfo(Owner, "LIEFERUNG")),
        ];

        var inferred = Infer(tables, keys, [new(Auftrag, "V_KUNDE_ID"), new(Auftrag, "BESTELLUNG_ID"), new(new TableRef("OTHER", "LIEFERUNG"), "SDKUNDE_ID")]);

        Assert.Empty(inferred);
    }

    [Fact]
    public void An_audit_table_is_never_a_source()
    {
        var audit = new TableRef(Owner, "AUDIT_AUFTRAG");

        var inferred = Infer([.. Tables, new(Owner, "AUDIT_AUFTRAG", TableKind.Table)], columns: [new(audit, "SDKUNDE_ID")], audit: new HashSet<TableRef> { audit });

        Assert.Empty(inferred);
    }

    [Fact]
    public void Without_key_named_columns_nothing_is_inferred() => Assert.Empty(Infer(columns: []));
}
