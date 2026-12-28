using FerretSharp.Core.Audit;
using FerretSharp.Core.Quality;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using NSubstitute;

namespace FerretSharp.Core.Tests.Quality;

/// <summary>Which relationships the data quality check looks at (WP-43, decisions of the user 2026-12-28).</summary>
public sealed class CheckedRelationsTests
{
    private const string Owner = "APP";
    private static readonly TableRef Kunden = new(Owner, "KUNDEN");
    private static readonly TableRef Auftrag = new(Owner, "AUFTRAG");
    private static readonly TableRef AuditAuftrag = new(Owner, "AUDIT_AUFTRAG");
    private static readonly TableRef Beleg = new(Owner, "BELEG");
    private static readonly TableRef Posten = new(Owner, "V_POSTEN");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ForeignKeyInfo Fk(string name, TableRef from, string column, TableRef to, string key, FkSource source = FkSource.Declared, bool enforced = false) =>
        new(name, from, [column], to, [key], source) { Enforced = enforced };

    private static async Task<SchemaCache> SchemaAsync(ForeignKeyInfo[] declared, ForeignKeyInfo[] model, params KeyNamedColumn[] named)
    {
        var reader = FakeDatabase.Reader(
            new(Owner, "AUDIT_AUFTRAG", TableKind.Table), new(Owner, "AUFTRAG", TableKind.Table), new(Owner, "BELEG", TableKind.Table),
            new(Owner, "KUNDEN", TableKind.Table), new(Owner, "V_POSTEN", TableKind.View));
        reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(declared);
        reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns([new PrimaryKeyInfo(Auftrag, ["AUFTRAG_ID"]), new PrimaryKeyInfo(Kunden, ["KUNDE_ID"])]);
        reader.GetKeyNamedColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns(named);
        var schema = new SchemaCache(reader, Owner);
        schema.UseAuditTemplate(() => AuditTemplates.Default);
        await schema.LoadAsync(Ct);
        schema.SetForeignKeys(FkSource.ClrModel, model);
        return schema;
    }

    [Fact]
    public async Task Everything_no_enforced_constraint_vouches_for_is_checked_by_kind_tables_before_views()
    {
        var schema = await SchemaAsync(
            [Fk("FK_OK", Auftrag, "KUNDE_ID", Kunden, "KUNDE_ID", enforced: true), Fk("FK_OFF", Beleg, "KD", Kunden, "KUNDE_ID")],
            [Fk("Auftrag.Rechnungskunde", Auftrag, "RE_KUNDE_ID", Kunden, "KUNDE_ID", FkSource.ClrModel)],
            new KeyNamedColumn(Posten, "AUFTRAG_ID"), new KeyNamedColumn(Beleg, "AUFTRAG_ID"));

        var relations = CheckedRelations.Of(schema);

        Assert.Equal(
            [
                ("Auftrag.Rechnungskunde", CheckedRelationKind.Model, true, true),
                ("FK_OFF", CheckedRelationKind.NotEnforced, true, false), // it is there already: enabled, not created
                ("AUFTRAG_ID", CheckedRelationKind.Inferred, true, true),
                ("AUFTRAG_ID", CheckedRelationKind.Inferred, false, false),
            ],
            relations.All.Select(r => (r.Relation.Name, r.Kind, r.FromTable, r.ConstraintPossible)));
        Assert.Equal([Beleg, Posten], relations.All.Skip(2).Select(r => r.Relation.From));
    }

    [Fact]
    public async Task Audit_tables_are_left_out_and_counted()
    {
        var schema = await SchemaAsync([], [Fk("AuditAuftrag.Kunde", AuditAuftrag, "KUNDE_ID", Kunden, "KUNDE_ID", FkSource.ClrModel)]);

        var relations = CheckedRelations.Of(schema);

        Assert.Empty(relations.All);
        Assert.Equal(schema.AuditBaseOf(AuditAuftrag) is null ? 0 : 1, relations.AuditTables);
        Assert.Equal(1, relations.AuditTables);
    }

    [Fact]
    public async Task A_constraint_is_possible_only_on_the_whole_primary_key()
    {
        var schema = await SchemaAsync([], [Fk("Beleg.Kunde", Beleg, "KUERZEL", Kunden, "KUERZEL", FkSource.ClrModel)]);

        Assert.False(Assert.Single(CheckedRelations.Of(schema).All).ConstraintPossible);
    }
}
