using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>Copy to another connection (WP-42): where it can go, what the dialog chooses, and the write as one action.</summary>
public sealed class SubgraphCopyTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ColumnInfo Col(string name) => new(name, "NUMBER", null, false, 10, 0, true, false, null, 0);

    private static TableDetails Table(string owner, string name, params string[] columns) =>
        new(new TableSummary(owner, name, TableKind.Table), [.. columns.Select(Col)], [columns[0]], [], false);

    private static readonly TableDetails Kunde = Table("APP", "KUNDE", "ID");
    private static readonly TableDetails Auftrag = Table("APP", "AUFTRAG", "ID", "KUNDE_ID");
    private static readonly TableDetails Position = Table("APP", "POSITION", "ID", "AUFTRAG_ID");
    private static readonly ForeignKeyInfo AuftragKunde = new("FK_AUFTRAG_KUNDE", Auftrag.Table.Ref, ["KUNDE_ID"], Kunde.Table.Ref, ["ID"], FkSource.Declared);
    private static readonly ForeignKeyInfo PositionAuftrag = new("FK_POSITION_AUFTRAG", Position.Table.Ref, ["AUFTRAG_ID"], Auftrag.Table.Ref, ["ID"], FkSource.Declared);
    private static readonly RelationGraph Relations = new([AuftragKunde, PositionAuftrag]);

    /// <summary>The source has customer 1 with order 10 and its position 100; the target has the same tables, empty.</summary>
    /// <param name="targetError">What reading in the target throws; null: nothing.</param>
    private IDataAccess _sourceOfDraft = null!;

    private async Task<SubgraphCopyDraft> DraftAsync(bool writable = true, Exception? targetError = null)
    {
        var rows = new Dictionary<TableRef, RowData[]>
        {
            [Kunde.Table.Ref] = [new(new RowKey.PrimaryKey([1m]), [1m])],
            [Auftrag.Table.Ref] = [new(new RowKey.PrimaryKey([10m]), [10m, 1m])],
            [Position.Table.Ref] = [new(new RowKey.PrimaryKey([100m]), [100m, 10m])],
        };
        var source = Substitute.For<IDataAccess>();
        source.ReadByKeysAsync(default!, default, default!, default, default, default).ReturnsForAnyArgs(call =>
        {
            var table = call.ArgAt<TableDetails>(0);
            var column = call.ArgAt<IReadOnlyList<int>?>(1)![0];
            var keys = call.ArgAt<IReadOnlyList<IReadOnlyList<object>>>(2).Select(k => k[0]).ToHashSet();
            return Task.FromResult<IReadOnlyList<RowData>>([.. rows[table.Table.Ref].Where(r => keys.Contains(r.Values[column]!))]);
        });
        _sourceOfDraft = source;
        var target = Substitute.For<IDataAccess>();
        target.ReadByKeysAsync(default!, default, default!, default, default, default).ReturnsForAnyArgs(
            targetError is null ? Task.FromResult<IReadOnlyList<RowData>>([]) : Task.FromException<IReadOnlyList<RowData>>(targetError));

        var reader = Substitute.For<ISchemaReader>();
        TableDetails[] targetTables = [.. new[] { Kunde, Auftrag, Position }.Select(t => t with { Table = t.Table with { Owner = "TEST" } })];
        reader.GetTablesAsync("TEST", Arg.Any<CancellationToken>()).Returns([.. targetTables.Select(t => t.Table)]);
        reader.GetSynonymTargetsAsync("TEST", Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetPlSqlObjectsAsync("TEST", Arg.Any<CancellationToken>()).Returns([]);
        reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(call => targetTables.Single(t => t.Table == call.Arg<TableSummary>()));
        reader.GetTableTriggersAsync(Arg.Any<TableRef>(), Arg.Any<CancellationToken>()).Returns([]);
        var schema = new SchemaCache(reader, "TEST");
        await schema.LoadAsync(Ct);

        var all = new[] { Kunde, Auftrag, Position }.ToDictionary(t => t.Table.Ref);
        return new SubgraphCopyDraft(
            "DEV", "APP", Relations, Kunde, [new RowKey.PrimaryKey([1m])], _ => Task.FromResult(source),
            (table, _) => Task.FromResult(all.GetValueOrDefault(table)),
            [new CopyTarget(Guid.NewGuid(), Guid.NewGuid(), "TEST · Workspace 1", () => writable, () => schema, _ => Task.FromResult(target))]);
    }

    [Fact]
    public async Task By_default_the_children_one_level_deep_are_chosen_and_deeper_paths_bring_their_prefix()
    {
        var draft = await DraftAsync();

        Assert.Equal([AuftragKunde], draft.ChildrenBelow([]));
        Assert.True(draft.IsChosen([AuftragKunde]));
        Assert.Equal([PositionAuftrag], draft.ChildrenBelow([AuftragKunde]));
        Assert.False(draft.IsChosen([AuftragKunde, PositionAuftrag]));

        draft.Toggle([AuftragKunde]);
        draft.Toggle([AuftragKunde, PositionAuftrag]);
        Assert.True(draft.IsChosen([AuftragKunde]));
        Assert.True(draft.IsChosen([AuftragKunde, PositionAuftrag]));

        draft.Toggle([AuftragKunde]);
        Assert.False(draft.IsChosen([AuftragKunde, PositionAuftrag])); // off takes the longer path along
        Assert.Empty(draft.Traversal.Children);
    }

    /// <summary>Review WP-87: the copy writes – an inferred relationship takes neither children nor parents along until switched on.</summary>
    [Fact]
    public void Inferred_relationships_are_off_by_default_for_children_and_parents()
    {
        var notiz = new TableRef("APP", "NOTIZ");
        var land = new TableRef("APP", "LAND");
        var notizKunde = new ForeignKeyInfo("ID", notiz, ["ID"], Kunde.Table.Ref, ["ID"], FkSource.Convention);
        var kundeLand = new ForeignKeyInfo("LAND_ID", Kunde.Table.Ref, ["LAND_ID"], land, ["LAND_ID"], FkSource.Convention);
        var draft = new SubgraphCopyDraft(
            "DEV", "APP", new RelationGraph([AuftragKunde, notizKunde, kundeLand]), Kunde, [new RowKey.PrimaryKey([1m])],
            _ => Task.FromResult(Substitute.For<IDataAccess>()), (_, _) => Task.FromResult<TableDetails?>(null), []);

        Assert.True(draft.IsChosen([AuftragKunde]));
        Assert.False(draft.IsChosen([notizKunde]));
        Assert.True(draft.IsParentSkipped(kundeLand));
        Assert.False(draft.IsParentSkipped(AuftragKunde));

        draft.ToggleParent(kundeLand);
        draft.Toggle([notizKunde]);

        Assert.False(draft.IsParentSkipped(kundeLand));
        Assert.True(draft.IsChosen([notizKunde]));
    }

    [Fact]
    public async Task Paths_end_at_three_levels()
    {
        var draft = await DraftAsync();

        Assert.Empty(draft.ChildrenBelow([AuftragKunde, PositionAuftrag, PositionAuftrag]));
    }

    [Fact]
    public async Task Reading_plans_the_copy_and_a_changed_choice_asks_to_read_again()
    {
        var draft = await DraftAsync();
        draft.Toggle([AuftragKunde, PositionAuftrag]);

        await draft.LoadAsync(null, Ct);

        Assert.Equal(CopyStage.Planned, draft.Stage);
        Assert.Equal(3, draft.Graph!.RowCount);
        Assert.Equal(["KUNDE", "AUFTRAG", "POSITION"], draft.Plan!.Tables.Select(t => t.Table.Name));
        Assert.True(draft.CanCopy);
        var write = draft.Write(5);
        Assert.Equal("Kopie aus DEV: 3 Zeilen", write.Description);
        Assert.All(write.Steps, s => Assert.Equal("TEST", s.Table.Table.Owner));

        draft.ToggleParent(AuftragKunde);
        Assert.Equal(CopyStage.Choosing, draft.Stage);
        Assert.False(draft.CanCopy);
        Assert.Throws<InvalidOperationException>(() => draft.Write(5));
        Assert.Equal([RelationGraph.KeyOf(AuftragKunde)], draft.Traversal.SkippedParents);
    }

    [Fact]
    public async Task The_parent_tree_starts_at_the_start_table_and_the_tables_of_the_chosen_paths_and_counts_after_reading()
    {
        var draft = await DraftAsync();
        Assert.Equal([Kunde.Table.Ref, Auftrag.Table.Ref], draft.ParentRoots);
        draft.Toggle([AuftragKunde, PositionAuftrag]);
        Assert.Equal([Kunde.Table.Ref, Auftrag.Table.Ref, Position.Table.Ref], draft.ParentRoots);
        Assert.Null(draft.ReachedAlong([AuftragKunde]));

        await draft.LoadAsync(null, Ct);

        Assert.Equal(1, draft.ReachedAlong([AuftragKunde]));
        Assert.Equal(1, draft.ReachedAlong([AuftragKunde, PositionAuftrag]));
        Assert.Equal(1, draft.ParentsAlong(AuftragKunde));
        draft.ToggleParent(PositionAuftrag);
        Assert.Null(draft.ParentsAlong(PositionAuftrag)); // switched off, and the read no longer fits
    }

    /// <summary>E2E: under the orders of a customer the tree showed ORDER → CUSTOMER again, the way back to the start rows.</summary>
    [Fact]
    public async Task The_parent_tree_leaves_out_the_relationships_of_the_chosen_paths()
    {
        var draft = await DraftAsync();
        Assert.Empty(draft.ParentsBelow(Auftrag.Table.Ref));
        Assert.Equal([PositionAuftrag], draft.ParentsBelow(Position.Table.Ref)); // not on a chosen path yet

        draft.Toggle([AuftragKunde, PositionAuftrag]);
        Assert.Empty(draft.ParentsBelow(Position.Table.Ref));

        draft.Toggle([AuftragKunde]);
        Assert.Equal([AuftragKunde], draft.ParentsBelow(Auftrag.Table.Ref));
    }

    [Fact]
    public async Task A_target_that_may_not_write_plans_but_does_not_copy()
    {
        var draft = await DraftAsync(writable: false);

        await draft.LoadAsync(null, Ct);

        Assert.Equal(CopyStage.Planned, draft.Stage);
        Assert.False(draft.CanCopy);
    }

    [Fact]
    public async Task Reading_the_source_and_checking_the_target_are_separate_steps_each_with_its_own_errors()
    {
        var draft = await DraftAsync(targetError: new DatabaseException("ORA-03113: end-of-file on communication channel"));

        Assert.True(await draft.CollectAsync(null, Ct));
        Assert.Equal(CopyStage.Loading, draft.Stage);

        await Assert.ThrowsAsync<DatabaseException>(() => draft.PlanAsync(Ct));
        Assert.Equal(CopyStage.Choosing, draft.Stage);
        Assert.Null(draft.Plan);

        await draft.PlanAsync(Ct); // nothing collected any more: does nothing
        Assert.Equal(CopyStage.Choosing, draft.Stage);
    }

    [Fact]
    public async Task Targets_are_the_workspaces_of_the_other_connections_a_locked_prod_among_them()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        await _app.OpenAsync(TestApp.Profile("Dev", ConnectionKind.Dev));

        var targets = CopyTargets.Targets(_app.Hub, test.Active, _app.Settings.Current);

        Assert.Equal(["PROD · Prod · Workspace 1", "DEV · Dev · Workspace 1"], targets.Select(t => t.Label)); // Prod can be told by more than its name
        Assert.Equal([false, true], targets.Select(t => t.Writable));
        Assert.DoesNotContain(targets, t => t.ConnectionId == test.Id);
        await _app.Hub.Open.Single(s => s.Profile!.Name == "Dev").Active.DisconnectAsync();
        Assert.Single(CopyTargets.Targets(_app.Hub, test.Active, _app.Settings.Current)); // connected ones only
        Assert.All(targets, t => Assert.Same(_app.Hub.Open.Single(s => s.Id == t.ConnectionId).Active, t.Connection));
    }

    [Fact]
    public async Task A_target_unlocked_while_the_dialog_is_open_may_write()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var prod = await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        var target = Assert.Single(CopyTargets.Targets(_app.Hub, test.Active, _app.Settings.Current));
        Assert.False(target.Writable);

        await prod.Workspaces.UnlockAsync(target.WorkspaceId, Ct);

        Assert.True(target.Writable);
    }

    [Fact]
    public async Task A_copy_is_one_action_of_the_target_and_a_locked_target_refuses_it()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var prod = await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        var details = _app.KundenDetails;
        var copy = new CopyWrite("Kopie aus DEV: 1 Zeile", [new CopyInsert(details, DmlBuilder.InsertBatch(details, [0], [[1m]]))]);

        var action = await _app.Editing.CopyAsync(_app.WorkspaceOf(test), copy, Ct);

        Assert.NotNull(action);
        Assert.Equal(WriteActionKind.Copy, action.Kind);
        Assert.Equal([action], test.Workspaces.ActionsOf(test.Workspaces.Active!.Id));
        Assert.Null(await _app.Editing.CopyAsync(_app.WorkspaceOf(prod), copy, Ct));
        Assert.Equal(Core.Resources.OracleText.WorkspaceReadOnly, _app.Shell.Notice?.Text);
    }

    /// <summary>
    /// Deep review 3.83.0 copy-export-restore, A15: the target connected again – maybe to another database –, or was rolled back: the rows
    /// the plan found there are not the ones the copy would meet.
    /// </summary>
    [Theory]
    [InlineData("written")]
    [InlineData("written while it was checked")] // code review R20, K2: the state was taken after the checks
    [InlineData("reconnected")]
    [InlineData("nothing")]
    public async Task A_plan_holds_only_for_the_target_as_it_was_checked(string what)
    {
        var draft = await PlannedAsync(what == "written while it was checked" ? target => _app.WriteAsync(target).GetAwaiter().GetResult() : null);
        Assert.Equal(what != "written while it was checked", draft.Draft.CanCopy);

        if (what == "written")
        {
            await _app.WriteAsync(draft.Target);
        }
        else if (what == "reconnected")
        {
            await draft.Target.Workspaces.ResetSessionAsync(draft.Target.Workspaces.Active!.Id);
        }

        Assert.Equal(what != "nothing", draft.Draft.TargetChanged);
        Assert.Equal(what == "nothing", draft.Draft.CanCopy);
    }

    /// <summary>A copy of customer 1 out of Prod into the workspace of a test connection, read and planned.</summary>
    private async Task<(SubgraphCopyDraft Draft, ConnectionScope Source, ConnectionScope Target)> PlannedAsync(Action<ConnectionScope>? whileChecked = null)
    {
        var source = await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        var target = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.ByKeys = (_, table, _) =>
        {
            if (_planned++ == 0)
            {
                return [new RowData(new RowKey.PrimaryKey([1m]), [.. table.Columns.Select((_, i) => i == 0 ? (object?)1m : null)])];
            }

            whileChecked?.Invoke(target);
            return [];
        };
        var draft = CopyTargets.Draft(_app.Hub, source.Active, _app.Settings.Current, source.Workspaces, source.Workspaces.Active!.Id, _app.KundenDetails, [new RowKey.PrimaryKey([1m])])!;
        await draft.LoadAsync(null, Ct);
        return (draft, source, target);
    }

    private int _planned;

    /// <summary>
    /// Deep review 3.83.0 copy-export-restore, A14: the target masks nothing, the values are Prod's – an update that failed there wrote the
    /// whole row into the log. Also when the copy is applied again.
    /// </summary>
    [Fact]
    public async Task A_copy_out_of_prod_that_fails_is_logged_without_its_values()
    {
        var (draft, _, target) = await PlannedAsync();
        var write = draft.Write(3);
        Assert.True(write.MasksValues);
        var editor = (FakeDataEditor)await target.Workspaces.GetEditorAsync(target.Workspaces.Active!.Id, Ct);
        editor.FailCopy = _ => new DatabaseException("connection lost", "ORA-03113")
        {
            Statement = new QuerySpec("UPDATE T SET A = :v1", [new QueryParameter("v1", "geheim", OracleTypeHint.Varchar2)]),
        };

        Assert.Null(await _app.Editing.CopyAsync(_app.WorkspaceOf(target), write, Ct));

        var log = string.Join("\n", _app.Log.Lines);
        Assert.Contains("ORA-03113", log, StringComparison.Ordinal);
        Assert.DoesNotContain("geheim", log, StringComparison.Ordinal);
    }

    /// <summary>Deep review 3.83.0 copy-export-restore, A28: waiting for a key someone else inserted, a redo ended only with the session, and the transaction with it.</summary>
    [Fact]
    public async Task A_redo_that_waits_is_cancelled_in_the_status_bar()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(test);
        var details = _app.KundenDetails;
        var copied = (await _app.Editing.CopyAsync(workspace, new CopyWrite("Kopie", [new CopyInsert(details, DmlBuilder.InsertBatch(details, [0], [[1m]]))]), Ct))!;
        await _app.Editing.UndoLastAsync(workspace);
        var editor = (FakeDataEditor)await test.Workspaces.GetEditorAsync(workspace.WorkspaceId, Ct);
        var waits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        editor.HoldCopy = async ct =>
        {
            waits.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        await _app.Lifecycle.RequestRedo(workspace, copied);

        var redoing = _app.Lifecycle.RedoConfirmedAsync();
        await waits.Task.WaitAsync(Wait.Limit, Ct);
        Assert.Single(_app.Shell.BackgroundReads.Writes).Cancel();
        await redoing.WaitAsync(Wait.Limit, Ct);

        Assert.Empty(_app.Shell.BackgroundReads.Writes);
        Assert.Empty(test.Workspaces.ActionsOf(workspace.WorkspaceId));
        Assert.Null(_app.Shell.ErrorDetails);
    }

    /// <summary>
    /// Deep review 3.83.0 copy-export-restore, A17, C2: a copy needs whole LOBs, but knows their size first; the conflict mode chosen for
    /// one target is not the next one's; parents switched off are checked in the target.
    /// </summary>
    [Fact]
    public async Task Lobs_are_read_whole_after_their_size_and_a_choice_belongs_to_its_target()
    {
        var note = new TableDetails(new TableSummary("APP", "KUNDE", TableKind.Table), [Col("ID"), Col("TEXT") with { DataType = "CLOB" }], ["ID"], [], false);
        var length = 5L;
        var data = Substitute.For<IDataAccess>();
        var whole = 0;
        data.ReadByKeysAsync(default!, default, default!, default, default, Ct).ReturnsForAnyArgs(call =>
        {
            whole += call.ArgAt<bool>(3) ? 1 : 0;
            return Task.FromResult<IReadOnlyList<RowData>>([new RowData(new RowKey.PrimaryKey([1m]), [1m, call.ArgAt<bool>(3) ? "ganz!" : new LobValue("ga", length)])]);
        });
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync("TEST", Arg.Any<CancellationToken>()).Returns([note.Table with { Owner = "TEST" }]);
        reader.GetSynonymTargetsAsync("TEST", Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetPlSqlObjectsAsync("TEST", Arg.Any<CancellationToken>()).Returns([]);
        reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(note with { Table = note.Table with { Owner = "TEST" } });
        reader.GetTableTriggersAsync(Arg.Any<TableRef>(), Arg.Any<CancellationToken>()).Returns([]);
        var schema = new SchemaCache(reader, "TEST");
        await schema.LoadAsync(Ct);
        var target = Substitute.For<IDataAccess>();
        target.ReadByKeysAsync(default!, default, default!, default, default, Ct).ReturnsForAnyArgs([new RowData(new RowKey.PrimaryKey([1m]), [1m, null])]);
        CopyTarget To(string name) => new(Guid.NewGuid(), Guid.NewGuid(), name, () => true, () => schema, _ => Task.FromResult(target));
        var draft = new SubgraphCopyDraft("DEV", "APP", new RelationGraph([]), note, [new RowKey.PrimaryKey([1m])], _ => Task.FromResult(data),
            (_, _) => Task.FromResult<TableDetails?>(note), [To("TEST"), To("INT")]);

        await draft.LoadAsync(null, Ct);
        draft.SetMode(note.Table.Ref, ConflictMode.Update);
        Assert.Equal("ganz!", Assert.IsType<CopyUpdate>(Assert.Single(draft.Write(3).Steps)).Values[1]);

        draft.ChooseTarget(draft.Targets[1]);
        length = LobLimits.MaxLoadLength + 1;
        await draft.LoadAsync(null, Ct);
        Assert.StartsWith("KUNDE: Die Dokumente zum Kopieren sind zu groß", draft.LoadError, StringComparison.Ordinal);
        Assert.Equal(1, whole); // the second time their size was enough
        length = 5;
        await draft.LoadAsync(null, Ct);
        Assert.Equal(ConflictMode.Skip, draft.ModeOf(draft.Plan!.Tables[0]));
    }

    [Fact]
    public async Task A_parent_switched_off_and_missing_in_the_target_is_said_in_the_preview()
    {
        var draft = await DraftAsync();
        draft.Toggle([AuftragKunde]);
        var positions = new SubgraphCopyDraft("DEV", "APP", Relations, Position, [new RowKey.PrimaryKey([100m])],
            _ => Task.FromResult(_sourceOfDraft), (table, _) => Task.FromResult<TableDetails?>(new[] { Kunde, Auftrag, Position }.Single(t => t.Table.Ref == table)), draft.Targets);

        positions.ToggleParent(PositionAuftrag);
        await positions.LoadAsync(null, Ct);

        Assert.Contains(positions.Issues, i => i.Message.Contains("AUFTRAG", StringComparison.Ordinal) && i.Severity == CopySeverity.Warning);
    }

    /// <summary>Deep review 3.83.0 copy-export-restore, A22: the copy reads the rows again and has none of what the tab shows in yellow.</summary>
    [Fact]
    public async Task Selected_rows_with_changes_not_written_are_counted()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        var row = new RowData(new RowKey.PrimaryKey([1m]), [.. _app.KundenDetails.Columns.Select((_, i) => i == 0 ? (object?)1m : null)]);
        tab.TrackerFor(_app.KundenDetails, _app.Editing.GateOf(tab.WorkspaceId))!.Delete(row);

        Assert.Equal(1, CopyTargets.PendingOf(_app.WorkspaceOf(scope), TestApp.Kunden.Ref, [row.Key, new RowKey.PrimaryKey([2m])]));
        Assert.Equal(0, CopyTargets.PendingOf(_app.WorkspaceOf(scope), new TableRef("APP", "ANDERE"), [row.Key]));
    }

    /// <summary>"Cancel" of the dialog reaches the write (review 3.54.0, A2): nothing written, no error shown.</summary>
    [Fact]
    public async Task A_cancelled_copy_writes_nothing_and_says_nothing()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var details = _app.KundenDetails;
        var copy = new CopyWrite("Kopie aus DEV: 1 Zeile", [new CopyInsert(details, DmlBuilder.InsertBatch(details, [0], [[1m]]))]);

        Assert.Null(await _app.Editing.CopyAsync(_app.WorkspaceOf(test), copy, new CancellationToken(canceled: true)));

        Assert.Empty(test.Workspaces.ActionsOf(test.Workspaces.Active!.Id));
        Assert.Null(_app.Shell.ErrorDetails);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
