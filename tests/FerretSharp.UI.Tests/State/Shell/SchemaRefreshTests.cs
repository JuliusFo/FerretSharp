using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// After DDL (WP-22) and "Schema neu laden" the shell follows the new schema: tabs of tables whose structure changed build
/// their views again, a tab with uncommitted changes keeps its structure (they address columns by position) and says so.
/// </summary>
public sealed class SchemaRefreshTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_changed_table_rebuilds_its_tabs_one_with_uncommitted_changes_keeps_the_old_structure()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var workspace = app.WorkspaceOf(scope);
        var loaded = await scope.Active.Schema!.GetDetailsAsync(TestApp.Kunden, Ct);
        var plain = new TableTab(workspace.WorkspaceId, TestApp.Kunden) { Details = loaded };
        var notLoaded = new TableTab(workspace.WorkspaceId, TestApp.Kunden);
        workspace.Add(plain);
        workspace.Add(notLoaded);
        var pending = app.AddPendingWork(scope);
        pending.Details = loaded;

        var unchanged = await app.Lifecycle.RefreshSchemaAsync(scope);
        Assert.Null(unchanged.Error);
        Assert.Empty(unchanged.Warnings);
        Assert.Equal(0, plain.StructureVersion);

        // ALTER TABLE kunden ADD fax VARCHAR2(30)
        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("FAX", "VARCHAR2", 30, false, null, null, true, false, null, 2)],
        };
        var changed = await app.Lifecycle.RefreshSchemaAsync(scope);

        Assert.Equal(1, plain.StructureVersion);
        Assert.Equal(["ID", "FAX"], plain.Details!.Columns.Select(c => c.Name));
        Assert.Equal(0, notLoaded.StructureVersion); // loads the new structure when it is first shown
        Assert.Equal(0, pending.StructureVersion);
        Assert.Same(loaded, pending.Details);
        Assert.Equal(["KUNDEN"], changed.StaleTabs);
        Assert.Equal(
            ["„KUNDEN“ behält die alte Struktur, solange der Tab nicht committete Änderungen hat oder darin ein Wert eingegeben wird – danach zeigt er die neue."],
            changed.Warnings);
    }

    /// <summary>
    /// Deep review 3.84.0 schema-objects, A13: "Reload schema" during the check after connecting, or two schema changes in a row, read
    /// everything side by side. Now one after the other, and who comes while one waits shares it.
    /// </summary>
    [Fact]
    public async Task Refreshes_run_one_after_the_other_and_those_waiting_share_one()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var (reads, first) = (0, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        app.HoldTables = () => Interlocked.Increment(ref reads) == 1 ? first.Task : Task.CompletedTask;

        var running = app.Lifecycle.RefreshSchemaAsync(scope);
        await Wait.UntilAsync(() => Volatile.Read(ref reads) == 1, "the first one reads");
        app.Tables = [TestApp.Kunden, new TableSummary("APP_USER", "NEU", TableKind.Table)]; // DDL ran meanwhile: its refresh has to see it
        var afterDdl = app.Lifecycle.RefreshSchemaAsync(scope);
        var another = app.Lifecycle.RefreshSchemaAsync(scope);
        Assert.Equal(1, Volatile.Read(ref reads));

        first.SetResult();
        await Task.WhenAll(running, afterDdl, another);

        Assert.Equal(2, Volatile.Read(ref reads));
        Assert.Contains(scope.Active.Schema!.Tables, t => t.Name == "NEU");
        await app.Lifecycle.RefreshSchemaAsync(scope); // nothing left waiting: it reads again
        Assert.Equal(3, Volatile.Read(ref reads));
    }

    /// <summary>A failed refresh fails for its caller only; the one that waited for it reads.</summary>
    [Fact]
    public async Task A_refresh_waiting_for_one_that_fails_reads_all_the_same()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var fails = 1;
        app.FailSchemaRead = () => Interlocked.Decrement(ref fails) == 0 ? new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942") : null;

        var results = await Task.WhenAll(app.Lifecycle.RefreshSchemaAsync(scope), app.Lifecycle.RefreshSchemaAsync(scope));

        Assert.Equal(["ORA-00942", null], results.Select(r => r.Error?.ErrorCode));
    }

    /// <summary>A14: the connection went after the lists were read – each further tab waited for a session of its own.</summary>
    [Fact]
    public async Task A_connection_lost_while_the_tabs_are_compared_ends_the_comparison()
    {
        await using var app = new TestApp();
        app.Tables = [TestApp.Kunden, new TableSummary("APP_USER", "AUFTRAG", TableKind.Table)];
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var workspace = app.WorkspaceOf(scope);
        foreach (var table in app.Tables)
        {
            workspace.Add(new TableTab(workspace.WorkspaceId, table) { Details = await scope.Active.Schema!.GetDetailsAsync(table, Ct) });
        }

        var asked = 0;
        app.FailDetails = _ =>
        {
            Interlocked.Increment(ref asked);
            return new DatabaseException("ORA-03113: end-of-file on communication channel", "ORA-03113") { IsConnectionLost = true };
        };

        await app.Lifecycle.RefreshSchemaAsync(scope);

        Assert.Equal(1, asked);
    }

    /// <summary>
    /// R4a: an editable tab already has a tracker, empty or not. Kept after DDL, it addressed the new grid's columns by the
    /// old positions – an edit of D after dropping B was written to C.
    /// </summary>
    [Fact]
    public async Task A_rebuilt_tab_drops_its_empty_tracker_of_the_old_structure()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var workspace = app.WorkspaceOf(scope);
        var loaded = await scope.Active.Schema!.GetDetailsAsync(TestApp.Kunden, Ct);
        var tab = new TableTab(workspace.WorkspaceId, TestApp.Kunden) { Details = loaded };
        tab.TrackerFor(loaded, app.Editing.GateOf(workspace.WorkspaceId));
        workspace.Add(tab);

        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("FAX", "VARCHAR2", 30, false, null, null, true, false, null, 2)],
        };
        await app.Lifecycle.RefreshSchemaAsync(scope);

        Assert.Equal(1, tab.StructureVersion);
        Assert.Null(tab.Changes);
    }

    /// <summary>
    /// The views of a tab load its structure again whenever they are mounted (workspace switch): while uncommitted changes
    /// hold it to the old structure, they get that one, not the new one from the schema cache.
    /// </summary>
    [Fact]
    public void A_tab_with_changes_keeps_their_structure_one_without_takes_the_loaded_one()
    {
        var old = new TableDetails(TestApp.Kunden, [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1)], ["ID"], [], false);
        var current = old with { Columns = [.. old.Columns, new ColumnInfo("FAX", "VARCHAR2", 30, false, null, null, true, false, null, 2)] };
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        tab.TrackerFor(old, WriteGate.Open)!.AddRow();

        Assert.Same(old, tab.UseStructure(current));
        Assert.Same(old, tab.Details);

        tab.Changes!.Clear();
        Assert.Same(current, tab.UseStructure(current));
        Assert.Null(tab.Changes);
    }

    [Fact]
    public async Task A_stale_tab_shows_the_new_structure_after_rollback()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var pending = app.AddPendingWork(scope);
        pending.Details = pending.Changes!.Table;
        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("FAX", "VARCHAR2", 30, false, null, null, true, false, null, 2)],
        };
        await app.Lifecycle.RefreshSchemaAsync(scope);
        Assert.True(pending.StructureStale);

        Assert.True(await app.Editing.RollbackAsync(app.WorkspaceOf(scope)));

        Assert.False(pending.StructureStale);
        Assert.Null(pending.Changes); // the new grid makes a tracker for the new structure
        Assert.Equal(1, pending.StructureVersion);
    }

    /// <summary>Review 3.31.0, A30: discarding the changes kept the tab on the old structure until commit or rollback.</summary>
    [Fact]
    public async Task A_stale_tab_shows_the_new_structure_once_its_changes_are_discarded()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var pending = app.AddPendingWork(scope);
        pending.Details = pending.Changes!.Table;
        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("FAX", "VARCHAR2", 30, false, null, null, true, false, null, 2)],
        };
        await app.Lifecycle.RefreshSchemaAsync(scope);
        Assert.True(pending.StructureStale);

        pending.Changes.DiscardPending();
        app.Shell.NotifyChanged();

        Assert.False(pending.StructureStale);
        Assert.Null(pending.Changes);
        Assert.Equal(1, pending.StructureVersion);
    }

    /// <summary>
    /// Deep review 3.84.0 write path, A16: DDL of another workspace, or a schema read in the background, built the tab anew under a value
    /// being typed – in a window of its own as in the connection's. The tab waits until the value is finished.
    /// </summary>
    [Theory]
    [InlineData("own window", false)]
    [InlineData("own window", true)]
    [InlineData("connection's window", false)]
    [InlineData("form", false)]
    public async Task A_tab_a_value_is_typed_in_takes_the_new_structure_afterwards(string where, bool becomesPending)
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var workspace = app.WorkspaceOf(scope);
        var loaded = await scope.Active.Schema!.GetDetailsAsync(TestApp.Kunden, Ct);
        var tab = new TableTab(workspace.WorkspaceId, TestApp.Kunden) { Details = loaded };
        var tracker = tab.TrackerFor(loaded, app.Editing.GateOf(workspace.WorkspaceId))!;
        workspace.Add(tab);
        workspace.Activate(tab);
        var typing = true;
        var asked = 0;
        Func<Task<bool>> page = () =>
        {
            Interlocked.Increment(ref asked);
            return Task.FromResult(typing && where != "form");
        };
        app.Shell.TypedValuesOf += typed => typing && where == "form" && typed == tab;
        if (where == "own window")
        {
            app.Shell.ShowInOwnWindow(tab)!.Typing = page;
        }
        else
        {
            app.Window.Typing = page;
        }

        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("FAX", "VARCHAR2", 30, false, null, null, true, false, null, 2)],
        };
        var refreshed = await app.Lifecycle.RefreshSchemaAsync(scope);
        await app.Lifecycle.RefreshSchemaAsync(scope); // once more meanwhile: it waits only once
        app.Shell.NotifyChanged(); // every edit elsewhere does this

        Assert.Equal(["KUNDEN"], refreshed.StaleTabs);
        Assert.Equal((0, tracker), (tab.StructureVersion, tab.Changes));
        Assert.Equal(2, asked);

        app.Time.Advance(WorkspaceLifecycle.TypingRecheck);
        await Wait.UntilAsync(() => Volatile.Read(ref asked) > 2, "the page to be asked again");
        Assert.Equal((3, 0, true), (asked, tab.StructureVersion, tab.StructureHeld)); // still typing

        if (becomesPending)
        {
            tracker.AddRow(); // Enter: uncommitted changes hold the old structure, as before
        }

        typing = false;
        await Wait.UntilAsync(
            () =>
            {
                app.Time.Advance(WorkspaceLifecycle.TypingRecheck); // again: the timer may not be there yet
                return !tab.StructureHeld;
            },
            "the end of the typing");
        if (becomesPending)
        {
            Assert.Equal((0, true), (tab.StructureVersion, tab.StructureStale));
            tracker.DiscardPending();
            app.Shell.NotifyChanged();
        }

        await Wait.UntilAsync(() => tab.StructureVersion == 1, "the new structure");
        Assert.Equal((false, null), (tab.StructureStale, tab.Changes));
    }

    /// <summary>Code review fix-write-path-leftovers: the tab had pending changes already, and a value is typed in its form as they are discarded.</summary>
    [Fact]
    public async Task Discarding_the_changes_does_not_build_a_tab_anew_under_a_value_being_typed()
    {
        var (app, pending) = await StaleWhileTypingAsync(() => true);
        await using var _ = app;

        pending.Changes!.DiscardPending();
        app.Shell.NotifyChanged();

        Assert.Equal((0, true), (pending.StructureVersion, pending.StructureStale));
    }

    /// <summary>
    /// Code review fix-write-path-leftovers: once the value is taken over, the end of the transaction does not wait for the next look, which
    /// read with the old structure. One a rollback leaves in the form or the LOB editor still holds the tab.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_end_of_a_transaction_builds_a_tab_anew_unless_a_value_is_still_typed_in_it(bool stillTyping)
    {
        var typing = true;
        var (app, pending) = await StaleWhileTypingAsync(() => typing);
        await using var _ = app;
        typing = stillTyping;

        Assert.True(await app.Editing.RollbackAsync(app.Shell.FindWorkspace(pending.WorkspaceId)!));

        Assert.Equal((stillTyping ? 0 : 1, stillTyping, stillTyping), (pending.StructureVersion, pending.StructureStale, pending.StructureHeld));
    }

    /// <summary>
    /// Code review fix-write-path-leftovers: after DDL every table tab was read again, also one its changes hold to the old columns – of a
    /// column dropped meanwhile it showed ORA-00904 instead of its rows. With a new column only, the old ones still read.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_tab_held_to_a_dropped_column_is_not_read_again(bool dropped)
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var pending = app.AddPendingWork(scope);
        pending.Details = pending.Changes!.Table;
        var id = app.KundenDetails.Columns[0];
        app.KundenDetails = app.KundenDetails with { Columns = dropped ? [id with { Name = "NR" }] : [.. app.KundenDetails.Columns, id with { Name = "FAX", Position = 9 }] };
        await app.Lifecycle.RefreshSchemaAsync(scope);

        Assert.Equal((true, dropped), (pending.StructureStale, pending.KeepsItsRows)); // FerretGrid.ReloadAsync asks it
    }

    /// <summary>Cross-check of 2026-12-26, 2: the column was back as before, and the tab still only drew its rows until commit or rollback.</summary>
    [Fact]
    public async Task A_tab_reads_its_rows_again_once_the_dropped_column_is_back()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var pending = app.AddPendingWork(scope);
        pending.Details = pending.Changes!.Table;
        var before = app.KundenDetails;
        app.KundenDetails = before with { Columns = [before.Columns[0] with { Name = "NR" }] };
        await app.Lifecycle.RefreshSchemaAsync(scope);
        Assert.True(pending.KeepsItsRows);

        app.KundenDetails = before;
        await app.Lifecycle.RefreshSchemaAsync(scope);

        Assert.Equal((false, false, 0), (pending.StructureStale, pending.KeepsItsRows, pending.StructureVersion));
        Assert.True(pending.Changes!.HasChanges);
    }

    /// <summary>A tab with a pending row and a value typed in its form, whose table got a column.</summary>
    private static async Task<(TestApp App, TableTab Pending)> StaleWhileTypingAsync(Func<bool> typing)
    {
        var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var pending = app.AddPendingWork(scope);
        pending.Details = pending.Changes!.Table;
        app.Shell.TypedValuesOf += typed => typed == pending && typing();
        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("FAX", "VARCHAR2", 30, false, null, null, true, false, null, 2)],
        };
        await app.Lifecycle.RefreshSchemaAsync(scope);
        Assert.True(pending.StructureStale);
        return (app, pending);
    }

    [Fact]
    public async Task A_table_that_is_gone_closes_its_tabs()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var workspace = app.WorkspaceOf(scope);
        workspace.Add(new TableTab(workspace.WorkspaceId, new TableSummary("APP_USER", "GIBT_ES_NICHT_MEHR", TableKind.Table)));

        await app.Lifecycle.RefreshSchemaAsync(scope);

        Assert.DoesNotContain(workspace.TableTabs, t => t.Table.Name == "GIBT_ES_NICHT_MEHR");
    }

    /// <summary>
    /// The DDL confirmation names other workspaces of the connection with an open write transaction and the tables they
    /// wrote to: DDL on those fails or waits for them without a way to cancel it (ADR 0019).
    /// </summary>
    [Fact]
    public async Task Other_workspaces_with_written_changes_are_named_with_their_tables()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var first = scope.Workspaces.Active!.Id;
        var second = (await scope.Workspaces.CreateAsync("Zweiter")).Id;
        app.Shell.SyncWorkspaces(scope.Id, scope.Workspaces.Open, first, scope.Active.Schema!);
        Assert.Empty(app.Lifecycle.OtherWriters(first));

        await scope.Workspaces.ExecuteAsync(second, new QuerySpec("UPDATE \"APP_USER\".\"KUNDEN\" SET name = 'x' WHERE id = 1", []), Ct);
        await scope.Workspaces.ExecuteAsync(second, new QuerySpec("insert into auftrag (id) values (1)", []), Ct);

        var other = Assert.Single(app.Lifecycle.OtherWriters(first));
        Assert.Equal("Zweiter", other.Workspace);
        Assert.Equal(["AUFTRAG", "KUNDEN"], other.Tables);
        Assert.DoesNotContain(app.Lifecycle.OtherWriters(second), w => w.Tables.Count > 0); // the first one wrote nothing
    }

    /// <summary>
    /// DDL on a table another session holds (not started by the schema path, or ORA-00054 of DROP): the SQL editor names who
    /// holds it – if FerretSharp may read V$SESSION.
    /// </summary>
    [Fact]
    public async Task A_ddl_that_met_a_locked_table_names_who_holds_it()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var busy = new DatabaseException("Nicht gestartet …", inner: new TableBusyException("Nicht gestartet …"));
        var dropped = new DatabaseException("Sperre …", "ORA-00054");
        var holder = new LockHolder(42, "APP_USER", "jdoe", "PC-1234", "MeineApp.exe", "FerretSharp", "Workspace 2");

        app.LockHolders = [holder];
        var alter = await app.Lifecycle.LockOfAsync(scope, "ALTER TABLE kunden ADD (fax VARCHAR2(30))", busy);
        var drop = await app.Lifecycle.LockOfAsync(scope, "DROP TABLE app_user.kunden", dropped);
        app.LockHolders = null;
        var unknown = await app.Lifecycle.LockOfAsync(scope, "ALTER TABLE kunden ADD (fax VARCHAR2(30))", busy);

        Assert.Equal(TestApp.Kunden.Ref, alter!.Table);
        Assert.Equal([holder], alter.Holders);
        Assert.Equal([holder], drop!.Holders);
        Assert.Null(unknown!.Holders); // no rights: the list says so
        Assert.Null(await app.Lifecycle.LockOfAsync(scope, "ALTER TABLE kunden ADD (x NUMBER)", new DatabaseException("Spalte gibt es schon", "ORA-01430")));
        Assert.Null(await app.Lifecycle.LockOfAsync(scope, "ALTER TABLE gibt_es_nicht ADD (x NUMBER)", busy));
    }

    [Fact]
    public void Tables_with_new_differences_to_the_model_are_named_up_to_five()
    {
        static TableSummary Table(string name) => new("APP", name, TableKind.Table);
        var one = new SchemaRefreshResult(null, [Table("KUNDEN")], []);
        var many = new SchemaRefreshResult(null, [.. "ABCDEF".Select(c => Table(c.ToString()))], []);

        Assert.Equal(["Das C#-Modell weicht bei 1 Tabelle neu ab: KUNDEN"], one.Warnings);
        Assert.Equal(["Das C#-Modell weicht bei 6 Tabellen neu ab: A, B, C, D, E, …"], many.Warnings);
    }

    /// <summary>
    /// WP-104: after DDL the tables whose C# model differs in a new way are named with a link each, which opens the "Columns"
    /// view with the preview in the workspace that ran it; old differences do not count, nor a table whose designer change is
    /// not yet written (decisions of the user).
    /// </summary>
    [Fact]
    public async Task New_differences_to_the_model_link_the_preview_old_ones_and_a_designed_table_do_not()
    {
        await using var app = new TestApp();
        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2)],
        };
        var scope = await app.OpenWithProjectAsync(KundeModel);
        var workspace = app.WorkspaceOf(scope);

        var old = await app.Lifecycle.RefreshSchemaAsync(scope, workspace.WorkspaceId); // NAME without property: there before
        Assert.Empty(old.NewModelDrift);

        // ALTER TABLE kunden ADD fax VARCHAR2(30)
        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("FAX", "VARCHAR2", 30, true, null, null, true, false, null, 3)],
        };
        var added = await app.Lifecycle.RefreshSchemaAsync(scope, workspace.WorkspaceId);

        Assert.Equal(["KUNDEN"], added.NewModelDrift.Select(t => t.Name));
        var link = Assert.Single(added.Links);
        Assert.Equal("KUNDEN", link.Label);
        Assert.True(link.IsAvailable!());
        await link.Open();
        var tab = Assert.Single(workspace.TableTabs, t => t.Table.Ref == TestApp.Kunden.Ref);
        Assert.Equal(TabMode.Structure, tab.Mode);
        Assert.Equal(new CodeChangeRequest.ForDrift(TestApp.Kunden.Ref, DriftChoice.Default), tab.CodeChange);

        // Followed from the notice list of another window: the connection's window may be behind it (review WP-110, M5).
        ShellWindow? focused = null;
        app.Hub.FocusRequested += window => focused = window;
        await link.Open();
        Assert.Same(app.Window, focused);

        // The tab in a window of its own (WP-115) comes forward last (second pass, N1: the connection's window covered it).
        var satellite = app.Shell.ShowInOwnWindow(tab)!;
        var forward = new List<object>();
        app.Hub.FocusRequested += forward.Add;
        app.Shell.Work.Satellites.FocusRequested += forward.Add;
        await link.Open();
        Assert.Equal([app.Window, satellite], forward);
        app.Shell.ReturnFromSatellite(satellite);

        // A designer change of KUNDEN not yet written: its view shows it, the notice does not name the table again.
        tab.CodeChange = new CodeChangeRequest.ForTable(app.KundenDetails, [], new Dictionary<string, string>());
        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("MOBIL", "VARCHAR2", 30, true, null, null, true, false, null, 4)],
        };
        Assert.Empty((await app.Lifecycle.RefreshSchemaAsync(scope, workspace.WorkspaceId)).NewModelDrift);

        // Review WP-104, M4: a designer run that changed only an index or a comment leaves a request without column changes –
        // it hid the table from the notice, and the link kept it instead of opening the preview.
        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("TELEFON", "VARCHAR2", 30, true, null, null, true, false, null, 5)],
        };
        tab.CodeChange = new CodeChangeRequest.ForTable(app.KundenDetails, [], new Dictionary<string, string>());
        var indexOnly = await app.Lifecycle.RefreshSchemaAsync(scope, workspace.WorkspaceId);

        Assert.Equal(["KUNDEN"], indexOnly.NewModelDrift.Select(t => t.Name));
        await Assert.Single(indexOnly.Links).Open();
        Assert.Equal(new CodeChangeRequest.ForDrift(TestApp.Kunden.Ref, DriftChoice.Default), tab.CodeChange);
    }

    /// <summary>
    /// Review WP-104, K9: with only a model file nothing can be written into a project – the notice names the tables, without
    /// links to the preview.
    /// </summary>
    [Fact]
    public async Task With_only_a_model_file_new_differences_are_named_without_links()
    {
        await using var app = new TestApp();
        using var folder = new TestFolder();
        var file = folder.Combine("shop.ferretmodel.json");
        await ModelFile.WriteAsync(file, KundeModel, new ModelFileOrigin("Shop", "Debug", null, DateTimeOffset.UnixEpoch, null, null, "1.0.0"), Ct);
        var scope = await app.OpenAsync(TestApp.Profile("Test") with { ClrModelFile = file });
        await Wait.UntilAsync(() => scope.Models.Mapping is not null, "the model file is loaded");

        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("FAX", "VARCHAR2", 30, true, null, null, true, false, null, 3)],
        };
        var added = await app.Lifecycle.RefreshSchemaAsync(scope, app.WorkspaceOf(scope).WorkspaceId);

        Assert.Equal(["KUNDEN"], added.NewModelDrift.Select(t => t.Name));
        Assert.Empty(added.Links);
    }

    /// <summary>E2E of R29: with the schema from the cache the model comes while the check reads it – each start called every known difference new.</summary>
    [Fact]
    public async Task Differences_of_a_model_that_came_during_the_read_are_not_new()
    {
        await using var app = new TestApp();
        app.KundenDetails = app.KundenDetails with
        {
            Columns = [.. app.KundenDetails.Columns, new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2)],
        };
        var (model, read, reading) = (new TaskCompletionSource(), (Task)Task.CompletedTask, false);
        app.OnColumns = () => model.Task;
        app.Dictionary = reader => reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            Volatile.Write(ref reading, true);
            await read;
            return (IReadOnlyList<PrimaryKeyInfo>)[];
        });
        var scope = await app.OpenWithProjectAsync(KundeModel, mapped: false);
        var hold = new TaskCompletionSource();
        (read, reading) = (hold.Task, false);

        var refresh = app.Lifecycle.RefreshSchemaAsync(scope, app.WorkspaceOf(scope).WorkspaceId);
        await Wait.UntilAsync(() => Volatile.Read(ref reading), "the schema is being read");
        model.SetResult();
        await Wait.UntilAsync(() => scope.Models.Mapping is not null, "the model is there");
        hold.SetResult();

        var result = await refresh;
        Assert.Equal((null, null), (result.Error, result.ModelError));
        Assert.NotEmpty(FerretSharp.Core.ClrModel.ModelDrift.KeysOf(scope.Models.Mapping!)); // there is a difference, only no new one
        Assert.Empty(result.NewModelDrift);
    }

    /// <summary>KUNDEN with only the property Id.</summary>
    private static readonly ModelExport KundeModel = new(1, "8.0.0", "Shop.Ctx", "options", null,
    [
        new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [new("Id", "int", false, false, "ID", null, null, null, false, null)], ["Id"], [], "Kunden"),
    ]);
}
