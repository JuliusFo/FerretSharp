using FerretSharp.Core.Audit;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using NSubstitute;

namespace FerretSharp.Core.Tests.Audit;

/// <summary>What the database says about a table's audit objects (review 3.83.0 schema-compare-audit, C4): as it is now, and what the user may not see.</summary>
public sealed class AuditLoaderTests
{
    private static readonly TableSummary Audit = new("APP", "AUDIT_KUNDE", TableKind.Table);
    private static readonly PlSqlObjectSummary Trigger = new("APP", "KUNDE_AUDIT", PlSqlKind.Trigger, "VALID", null);
    private static readonly AuditNames Names = AuditTemplates.Default.NamesFor(new TableRef("APP", "KUNDE"));

    private readonly ISchemaReader _reader = FakeDatabase.Reader(Audit);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public AuditLoaderTests()
    {
        _reader.GetDetailsAsync(Audit, Arg.Any<CancellationToken>()).Returns(_ => new TableDetails(Audit, [], [], [], false));
        _reader.GetObjectInfoAsync(Audit, Arg.Any<CancellationToken>()).Returns(new ObjectInfo("VALID", null, null, "Changes", null, null, null, false, false));
        _reader.GetTriggerColumnsAsync("APP", "KUNDE_AUDIT", Arg.Any<CancellationToken>()).Returns(["ID"]);
    }

    private void Info(string? status, bool enabled = true) =>
        _reader.GetPlSqlInfoAsync(Arg.Any<PlSqlObjectSummary>(), Arg.Any<CancellationToken>()).Returns(new PlSqlObjectInfo(status ?? "N/A", null, null, null, null, null,
            new TriggerInfo("AFTER EACH ROW", "INSERT", new TableRef("APP", "KUNDE"), "TABLE", null, enabled)));

    private async Task<SchemaCache> CacheAsync(params PlSqlObjectSummary[] units)
    {
        _reader.GetPlSqlObjectsAsync("APP", Arg.Any<CancellationToken>()).Returns(units);
        var cache = new SchemaCache(_reader, "APP");
        await cache.LoadAsync(Ct);
        return cache;
    }

    [Theory]
    [InlineData("VALID", true, true)]
    [InlineData("INVALID", false, true)]
    [InlineData("VALID", true, false)]
    public async Task The_trigger_is_as_the_dictionary_has_it_now(string status, bool valid, bool enabled)
    {
        Info(status, enabled);

        var state = await AuditLoader.LoadAsync(await CacheAsync(Trigger), Names, Ct);

        Assert.Equal((valid, enabled, false), (state.Trigger!.Valid, state.Trigger.Enabled, state.Trigger.StateHidden));
        Assert.Equal(["ID"], state.Trigger.Columns);
        Assert.Equal("Changes", state.AuditTableComment);
    }

    /// <summary>A35: planned from the cached columns, the plan added one a colleague had added already.</summary>
    [Fact]
    public async Task The_audit_table_is_read_again_each_time()
    {
        Info("VALID");
        var cache = await CacheAsync(Trigger);
        await cache.GetDetailsAsync(Audit, Ct);

        await AuditLoader.LoadAsync(cache, Names, Ct);

        await _reader.Received(2).GetDetailsAsync(Audit, Arg.Any<CancellationToken>());
    }

    /// <summary>A30: with SELECT grants alone ALL_OBJECTS does not list the trigger, ALL_TRIGGERS still has it.</summary>
    [Fact]
    public async Task A_trigger_the_list_hides_is_there_with_its_state_unknown()
    {
        Info(null);

        var state = await AuditLoader.LoadAsync(await CacheAsync(), Names, Ct);

        Assert.True(state.Trigger!.StateHidden);
        Assert.Equal(new TableRef("APP", "KUNDE"), state.Trigger.Table);
    }

    /// <summary>Code review of R19, 10: made since the schema was read, it is not in the list either – but the dictionary says all of it.</summary>
    [Fact]
    public async Task A_trigger_made_since_the_schema_was_read_is_known_in_full()
    {
        Info("INVALID");

        var state = await AuditLoader.LoadAsync(await CacheAsync(), Names, Ct);

        Assert.Equal((false, false), (state.Trigger!.StateHidden, state.Trigger.Valid));
        Assert.Equal(["ID"], state.Trigger.Columns);
    }

    [Fact]
    public async Task A_trigger_no_view_has_is_missing()
    {
        _reader.GetPlSqlInfoAsync(Arg.Any<PlSqlObjectSummary>(), Arg.Any<CancellationToken>()).Returns(new PlSqlObjectInfo("N/A", null, null, null, null, null, null));

        Assert.Null((await AuditLoader.LoadAsync(await CacheAsync(), Names, Ct)).Trigger);
    }
}
