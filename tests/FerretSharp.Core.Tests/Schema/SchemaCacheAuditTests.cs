using FerretSharp.Core.Audit;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using NSubstitute;

namespace FerretSharp.Core.Tests.Schema;

/// <summary>The relationships an audit table gets from its base table (WP-63): outgoing only, with a link to its base row.</summary>
public sealed class SchemaCacheAuditTests
{
    private const string Owner = "APP";
    private static readonly TableRef Kunden = new(Owner, "KUNDEN");
    private static readonly TableRef Auftrag = new(Owner, "AUFTRAG");
    private static readonly TableRef AuditAuftrag = new(Owner, "AUDIT_AUFTRAG");
    private static readonly TableRef AuditKunden = new(Owner, "AUDIT_KUNDEN");
    private static readonly TableRef Position = new(Owner, "POSITION");

    private static readonly ForeignKeyInfo AuftragKunde = new("FK_AUFTRAG_KUNDE", Auftrag, ["KUNDE_ID"], Kunden, ["KUNDE_ID"], FkSource.Declared);
    private static readonly ForeignKeyInfo AuftragVorgaenger = new("FK_AUFTRAG_VORG", Auftrag, ["VORG_ID"], Auftrag, ["AUFTRAG_ID"], FkSource.Declared);
    private static readonly ForeignKeyInfo PositionAuftrag = new("FK_POS_AUFTRAG", Position, ["AUFTRAG_ID"], Auftrag, ["AUFTRAG_ID"], FkSource.Declared);

    private readonly ISchemaReader _reader = Substitute.For<ISchemaReader>();
    private IReadOnlyList<TableSummary> _tables =
    [
        new(Owner, "AUDIT_AUFTRAG", TableKind.Table), new(Owner, "AUFTRAG", TableKind.Table), new(Owner, "KUNDEN", TableKind.Table),
        new(Owner, "POSITION", TableKind.Table),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public SchemaCacheAuditTests()
    {
        _reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns(_ => _tables);
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        _reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns([AuftragKunde, AuftragVorgaenger, PositionAuftrag]);
        _reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns([new PrimaryKeyInfo(Auftrag, ["AUFTRAG_ID"]), new PrimaryKeyInfo(Kunden, ["KUNDE_ID"])]);
    }

    private async Task<SchemaCache> LoadAsync(AuditTemplate? template)
    {
        var cache = new SchemaCache(_reader, Owner);
        cache.UseAuditTemplate(() => template);
        await cache.LoadAsync(Ct);
        return cache;
    }

    /// <summary>WP-87: an audit table repeats its base table's columns, but it is no source of inferred relationships.</summary>
    [Fact]
    public async Task A_table_that_turns_out_to_be_an_audit_table_loses_its_inferred_relationships()
    {
        _reader.GetKeyNamedColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns([new KeyNamedColumn(AuditAuftrag, "KUNDE_ID"), new KeyNamedColumn(Kunden, "KUNDE_ID")]);
        AuditTemplate? template = null;
        var cache = new SchemaCache(_reader, Owner);
        cache.UseAuditTemplate(() => template);
        await cache.LoadAsync(Ct);
        Assert.Contains(cache.IncomingOf(Kunden), f => f.From == AuditAuftrag && f.IsInferred);

        template = AuditTemplates.Default;
        cache.RefreshAuditTemplate();

        Assert.DoesNotContain(cache.IncomingOf(Kunden), f => f.From == AuditAuftrag);
    }

    /// <summary>Review WP-87: the audit table's copy of an inferred relationship stays a guess (no <c>@target</c> over it), its base row is none.</summary>
    [Fact]
    public async Task An_audit_table_s_copy_of_an_inferred_relationship_is_inferred_its_base_row_is_not()
    {
        var land = new TableRef(Owner, "LAND");
        _tables = [.. _tables, new(Owner, "LAND", TableKind.Table)];
        _reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns([new PrimaryKeyInfo(Auftrag, ["AUFTRAG_ID"]), new PrimaryKeyInfo(Kunden, ["KUNDE_ID"]), new PrimaryKeyInfo(land, ["LAND_ID"])]);
        _reader.GetKeyNamedColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns([new KeyNamedColumn(Auftrag, "LAND_ID"), new KeyNamedColumn(land, "LAND_ID")]);
        var cache = await LoadAsync(AuditTemplates.Default);

        var links = cache.LinksOf(AuditAuftrag).ToList();

        Assert.True(Assert.Single(links, f => f.To == land).IsInferred);
        Assert.False(Assert.Single(links, f => f.Audit == AuditRelation.BaseRow).IsInferred);
    }

    private static string Text(ForeignKeyInfo fk) =>
        $"{fk.Name} {fk.From}({string.Join(", ", fk.FromColumns)}) → {fk.To}({string.Join(", ", fk.ToColumns)}) {fk.Source} {fk.Audit}";

    [Fact]
    public async Task An_audit_table_references_what_its_base_table_does_and_its_base_row()
    {
        var cache = await LoadAsync(AuditTemplates.Default);

        Assert.Equal(Auftrag, cache.AuditBaseOf(AuditAuftrag));
        Assert.Equal(
        [
            "AUFTRAG APP.AUDIT_AUFTRAG(AUFTRAG_ID) → APP.AUFTRAG(AUFTRAG_ID) Convention BaseRow",
            "FK_AUFTRAG_KUNDE APP.AUDIT_AUFTRAG(KUNDE_ID) → APP.KUNDEN(KUNDE_ID) Declared Copied",
            // The base table's relationship to itself still leads to the base table, not to another audit row.
            "FK_AUFTRAG_VORG APP.AUDIT_AUFTRAG(VORG_ID) → APP.AUFTRAG(AUFTRAG_ID) Declared Copied",
        ], cache.LinksOf(AuditAuftrag).Select(Text));
    }

    [Fact]
    public async Task Nothing_leads_into_an_audit_table()
    {
        var cache = await LoadAsync(AuditTemplates.Default);
        _ = cache.OutgoingOf(AuditAuftrag);

        Assert.Equal([AuftragVorgaenger, PositionAuftrag], cache.IncomingOf(Auftrag));
        Assert.Equal([AuftragKunde], cache.IncomingOf(Kunden));
        Assert.Empty(cache.IncomingOf(AuditAuftrag));
        Assert.Empty(cache.OutgoingOf(AuditAuftrag)); // the database's view: the copies are no constraints
        Assert.DoesNotContain(cache.ForeignKeys, f => f.From == AuditAuftrag || f.To == AuditAuftrag);
    }

    /// <summary>
    /// Decision of the user (R30): a cell of an audit table in a query result leads where the names beside it come from; the
    /// result's menu took only the table's own relationships.
    /// </summary>
    [Fact]
    public async Task A_result_row_of_an_audit_table_jumps_where_its_base_table_does()
    {
        var cache = await LoadAsync(AuditTemplates.Default);
        ColumnInfo Column(string name) => new(name, "NUMBER", null, true, null, null, false, false, null, 1);
        var details = new TableDetails(new TableSummary(Owner, "AUDIT_AUFTRAG", TableKind.Table), [Column("AUFTRAG_ID"), Column("KUNDE_ID"), Column("VORG_ID")], [], [], false);
        var sources = new SqlResultSources([new SqlResultSource(details, [(0, 0), (1, 1)])]); // without VORG_ID

        var jumps = sources.JumpsFor([new RowData(RowKey.None.Instance, [7m, 3m])], cache);

        Assert.Equal(["AUFTRAG", "KUNDEN"], jumps.Select(j => j.Jump.ForeignKey.To.Name).Order(StringComparer.Ordinal));
        Assert.All(jumps, j => Assert.Equal(JumpDirection.Outgoing, j.Jump.Direction));
    }

    [Fact]
    public async Task Other_tables_and_a_connection_without_template_keep_their_own()
    {
        var with = await LoadAsync(AuditTemplates.Default);
        var without = await LoadAsync(null);

        Assert.Equal([AuftragKunde, AuftragVorgaenger], with.LinksOf(Auftrag));
        Assert.Null(with.AuditBaseOf(Auftrag));
        Assert.Null(with.AuditBaseOf(AuditKunden)); // not in the schema
        Assert.Null(without.AuditBaseOf(AuditAuftrag));
        Assert.Empty(without.LinksOf(AuditAuftrag));
    }

    [Fact]
    public async Task A_base_table_without_primary_key_gives_no_base_row()
    {
        _tables = [.. _tables, new(Owner, "AUDIT_POSITION", TableKind.Table)];
        var cache = await LoadAsync(AuditTemplates.Default);
        var auditPosition = new TableRef(Owner, "AUDIT_POSITION");

        Assert.Equal([PositionAuftrag with { From = auditPosition, Audit = AuditRelation.Copied }], cache.LinksOf(auditPosition));
    }

    [Fact]
    public async Task Views_and_synonyms_are_no_audit_tables()
    {
        _tables = [new(Owner, "AUDIT_AUFTRAG", TableKind.View), new(Owner, "AUFTRAG", TableKind.Table)];
        var cache = await LoadAsync(AuditTemplates.Default);

        Assert.Null(cache.AuditBaseOf(AuditAuftrag));
    }

    /// <summary>C3: a template that cannot be used any more pairs nothing – the one before is another pattern.</summary>
    [Fact]
    public async Task A_template_that_broke_no_longer_counts()
    {
        AuditTemplate? template = AuditTemplates.Default;
        var cache = new SchemaCache(_reader, Owner);
        cache.UseAuditTemplate(() => template);
        await cache.LoadAsync(Ct);
        Assert.Equal(Auftrag, cache.AuditBaseOf(AuditAuftrag));

        template = null;
        cache.RefreshAuditTemplate();

        Assert.Null(cache.AuditBaseOf(AuditAuftrag));
        Assert.Null(cache.AuditTemplate);
    }

    /// <summary>A54: a slow look at the file answered after a newer one and brought the old template back.</summary>
    [Fact]
    public async Task A_late_answer_does_not_replace_a_newer_template()
    {
        using var slow = new ManualResetEventSlim();
        using var asked = new ManualResetEventSlim();
        var questions = 0;
        var cache = new SchemaCache(_reader, Owner);
        await cache.LoadAsync(Ct);
        cache.UseAuditTemplate(() =>
        {
            if (Interlocked.Increment(ref questions) > 1)
            {
                return AuditTemplates.Default;
            }

            asked.Set();
            slow.Wait(Ct);
            return null;
        });

        var first = Task.Run(cache.RefreshAuditTemplate, Ct);
        asked.Wait(Ct);
        cache.RefreshAuditTemplate();
        slow.Set();
        await first;

        Assert.Same(AuditTemplates.Default, cache.AuditTemplate);
    }

    [Fact]
    public async Task Another_template_pairs_anew()
    {
        _tables = [.. _tables, new(Owner, "AUFTRAG_H", TableKind.Table)];
        AuditTemplate? template = AuditTemplates.Default;
        var cache = new SchemaCache(_reader, Owner);
        cache.UseAuditTemplate(() => template);
        await cache.LoadAsync(Ct);
        Assert.Equal(Auftrag, cache.AuditBaseOf(AuditAuftrag));

        template = AuditTemplates.Parse("-- @audit-table {table}_H\n-- @trigger T_{table}\n-- @base-columns nullable\n-- @trigger-source\nX");
        Assert.Equal(Auftrag, cache.AuditBaseOf(AuditAuftrag)); // asked again only when told
        cache.RefreshAuditTemplate();

        Assert.Same(template, cache.AuditTemplate);
        Assert.Null(cache.AuditBaseOf(AuditAuftrag));
        Assert.Equal(Auftrag, cache.AuditBaseOf(new TableRef(Owner, "AUFTRAG_H")));
    }

    /// <summary>Review of WP-63: the template may sit on a share over the VPN – lookups while the grid renders never ask for it.</summary>
    [Fact]
    public async Task Lookups_do_not_ask_for_the_template()
    {
        var asked = 0;
        var cache = new SchemaCache(_reader, Owner);
        cache.UseAuditTemplate(() =>
        {
            asked++;
            return AuditTemplates.Default;
        });
        await cache.LoadAsync(Ct);

        for (var i = 0; i < 10; i++)
        {
            _ = cache.LinksOf(AuditAuftrag).ToList();
            _ = cache.AuditBaseOf(Auftrag);
        }

        Assert.Equal(1, asked);
        await cache.RefreshAsync(Ct);
        Assert.Equal(2, asked);
    }
}
