using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FerretSharp.Core.Tests.Schema;

public class SchemaCacheForeignKeySourceTests
{
    private const string Owner = "APP";
    private static readonly TableRef Kunden = new(Owner, "KUNDEN");
    private static readonly TableRef Auftrag = new(Owner, "AUFTRAG");
    private static readonly TableRef Mitarbeiter = new(Owner, "MITARBEITER");

    private readonly ISchemaReader _reader = Substitute.For<ISchemaReader>();
    private IReadOnlyList<ForeignKeyInfo> _declared = [new("FK_AUFTRAG_KUNDE", Auftrag, ["KUNDE_ID"], Kunden, ["KUNDE_ID"], FkSource.Declared)];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public SchemaCacheForeignKeySourceTests()
    {
        _reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns(
            [new TableSummary(Owner, "AUFTRAG", TableKind.Table), new TableSummary(Owner, "KUNDEN", TableKind.Table), new TableSummary(Owner, "MITARBEITER", TableKind.Table)]);
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        _reader.GetForeignKeysAsync(Arg.Is<IReadOnlyList<string>>(o => o.Contains(Owner)), Arg.Any<CancellationToken>()).Returns(_ => _declared);
    }

    private static ForeignKeyInfo Model(string name, TableRef from, string[] fromColumns, TableRef to, string[] toColumns) =>
        new(name, from, fromColumns, to, toColumns, FkSource.ClrModel);

    [Fact]
    public async Task Model_relationships_join_the_declared_ones_unless_a_declared_one_covers_them()
    {
        var cache = new SchemaCache(_reader, Owner);
        await cache.LoadAsync(Ct);
        var bearbeiter = Model("Auftrag.Bearbeiter", Auftrag, ["BEARBEITER_ID"], Mitarbeiter, ["ID"]);

        cache.SetForeignKeys(FkSource.ClrModel, [Model("Auftrag.Kunde", Auftrag, ["KUNDE_ID"], Kunden, ["KUNDE_ID"]), bearbeiter]);

        Assert.Equal(["FK_AUFTRAG_KUNDE", "Auftrag.Bearbeiter"], cache.OutgoingOf(Auftrag).Select(f => f.Name));
        Assert.Equal([bearbeiter], cache.IncomingOf(Mitarbeiter));
        Assert.Equal(2, cache.ForeignKeys.Count);
    }

    [Fact]
    public async Task Composite_relationships_are_the_same_whatever_the_column_order()
    {
        var position = new TableRef(Owner, "POSITION");
        _declared = [new("FK_LIEF_POS", Auftrag, ["AUFTRAG_ID", "POS_NR"], position, ["AUFTRAG_ID", "POS_NR"], FkSource.Declared)];
        var cache = new SchemaCache(_reader, Owner);
        await cache.LoadAsync(Ct);

        cache.SetForeignKeys(FkSource.ClrModel, [Model("Lieferung.Position", Auftrag, ["POS_NR", "AUFTRAG_ID"], position, ["POS_NR", "AUFTRAG_ID"])]);

        Assert.Equal(["FK_LIEF_POS"], cache.OutgoingOf(Auftrag).Select(f => f.Name));
    }

    [Fact]
    public async Task Model_relationships_survive_a_reload_and_give_way_to_a_constraint_added_since()
    {
        var cache = new SchemaCache(_reader, Owner);
        await cache.LoadAsync(Ct);
        cache.SetForeignKeys(FkSource.ClrModel, [Model("Auftrag.Bearbeiter", Auftrag, ["BEARBEITER_ID"], Mitarbeiter, ["ID"])]);

        await cache.RefreshAsync(Ct);
        Assert.Contains(cache.OutgoingOf(Auftrag), f => f.Source == FkSource.ClrModel);

        _declared = [.. _declared, new("FK_AUFTRAG_BEARBEITER", Auftrag, ["BEARBEITER_ID"], Mitarbeiter, ["ID"], FkSource.Declared)];
        await cache.RefreshAsync(Ct);
        Assert.All(cache.OutgoingOf(Auftrag), f => Assert.Equal(FkSource.Declared, f.Source));

        cache.SetForeignKeys(FkSource.ClrModel, []);
        Assert.Equal(2, cache.ForeignKeys.Count);
    }

    /// <summary>WP-87: a column named like another table's single-column key, related by neither the database nor the model.</summary>
    [Fact]
    public async Task Inferred_relationships_join_last_and_give_way_to_the_model_while_it_relates_their_column()
    {
        _reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns([new PrimaryKeyInfo(Kunden, ["KUNDE_ID"]), new PrimaryKeyInfo(Mitarbeiter, ["MITARBEITER_ID"])]);
        _reader.GetKeyNamedColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns(
            [new KeyNamedColumn(Auftrag, "KUNDE_ID"), new KeyNamedColumn(Auftrag, "MITARBEITER_ID"), new KeyNamedColumn(Kunden, "KUNDE_ID"),
             new KeyNamedColumn(Mitarbeiter, "MITARBEITER_ID")]);
        var cache = new SchemaCache(_reader, Owner);
        await cache.LoadAsync(Ct);

        Assert.Equal(["FK_AUFTRAG_KUNDE", "MITARBEITER_ID"], cache.OutgoingOf(Auftrag).Select(f => f.Name)); // KUNDE_ID is declared
        Assert.True(Assert.Single(cache.IncomingOf(Mitarbeiter)).IsInferred);
        Assert.Equal(4, cache.State?.KeyNamedColumns?.Count);

        cache.SetForeignKeys(FkSource.ClrModel, [Model("Auftrag.Bearbeiter", Auftrag, ["MITARBEITER_ID"], Mitarbeiter, ["MITARBEITER_ID"])]);
        Assert.DoesNotContain(cache.ForeignKeys, f => f.IsInferred);

        cache.SetForeignKeys(FkSource.ClrModel, []);
        Assert.Contains(cache.ForeignKeys, f => f.IsInferred);

        // A state kept by a version before WP-87 has no such columns: nothing inferred until the schema is read again.
        cache.Fill(cache.State! with { KeyNamedColumns = null });
        Assert.DoesNotContain(cache.ForeignKeys, f => f.IsInferred);
    }

    /// <summary>
    /// Review WP-87: the columns named like a key are an extra – a failed read loads the schema without inferred relationships
    /// and says so; a lost connection still ends loading like any other step.
    /// </summary>
    [Theory]
    [InlineData("ORA-01031", false)]
    [InlineData(null, false)] // the explorer session's limit (second pass, N1): a large schema must not hang the check each time
    [InlineData("ORA-03113", true)]
    public async Task A_failed_read_of_the_key_named_columns_loads_without_inferred_relationships_unless_the_connection_is_lost(string? code, bool lost)
    {
        _reader.GetKeyNamedColumnsAsync(Owner, Arg.Any<CancellationToken>()).ThrowsAsync(new DatabaseException("refused", code));
        var cache = new SchemaCache(_reader, Owner);
        var failed = new List<string?>();
        cache.KeyNamedColumnsFailed += ex => failed.Add(ex.ErrorCode);

        if (lost)
        {
            await Assert.ThrowsAsync<DatabaseException>(() => cache.LoadAsync(Ct));
            Assert.Empty(failed);
            return;
        }

        await cache.LoadAsync(Ct);

        Assert.Equal([code], failed);
        Assert.Equal(["FK_AUFTRAG_KUNDE"], cache.ForeignKeys.Select(f => f.Name));
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS3: the empty list of a failed read replaced the columns known before, also in the cache for the next
    /// start, and what was linked along them was taken for gone.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failed_read_of_the_key_named_columns_keeps_what_was_known(bool readBefore)
    {
        _reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([new PrimaryKeyInfo(Mitarbeiter, ["MITARBEITER_ID"])]);
        var cache = new SchemaCache(_reader, Owner);
        if (readBefore)
        {
            _reader.GetKeyNamedColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns([new KeyNamedColumn(Auftrag, "MITARBEITER_ID"), new KeyNamedColumn(Mitarbeiter, "MITARBEITER_ID")]);
            await cache.LoadAsync(Ct);
        }

        SchemaState? kept = null;
        cache.Loaded = (state, _) =>
        {
            kept = state;
            return Task.CompletedTask;
        };
        _reader.GetKeyNamedColumnsAsync(Owner, Arg.Any<CancellationToken>()).ThrowsAsync(new DatabaseException("took too long", null));
        await cache.LoadAsync(Ct);

        var inferred = new ForeignKeyInfo("MITARBEITER_ID", Auftrag, ["MITARBEITER_ID"], Mitarbeiter, ["MITARBEITER_ID"], FkSource.Convention);
        Assert.Equal(readBefore ? 2 : null, kept!.KeyNamedColumns?.Count);
        Assert.Equal(readBefore, cache.ForeignKeys.Any(f => f.IsInferred));
        Assert.Equal(readBefore, cache.KnowsRelationsLike(inferred));
        Assert.True(cache.KnowsRelationsLike(cache.ForeignKeys[0])); // a constraint that is not there is gone
    }

    [Fact]
    public void Declared_foreign_keys_cannot_be_replaced() =>
        Assert.Throws<ArgumentException>(() => new SchemaCache(_reader, Owner).SetForeignKeys(FkSource.Declared, []));
}
