using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.Time.Testing;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// What agents do in the window (WP-99 M3): tabs in the connection's active workspace, marked and limited, and proposals that
/// become pending changes only when the user accepts – all or none, never in a locked workspace or over pending work.
/// </summary>
public sealed class AgentWindowTests : IAsyncDisposable
{
    private static readonly TableDetails Kunden = new(
        TestApp.Kunden,
        [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1), new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2)],
        ["ID"], [], false);

    private readonly TestApp _app = new();

    private WorkspaceLifecycle Lifecycle => _app.Lifecycle;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RowData Row(decimal id, string name) => new(new RowKey.PrimaryKey([id]), [id, name]);

    /// <summary>Hands the request to the window as the shell does; the answer the agent gets.</summary>
    private Task<string> Ask(object payload)
    {
        var request = new AgentUiRequest(payload);
        Lifecycle.HandleAgentRequest(request);
        return request.Answer;
    }

    private static AgentProposal Proposal(Guid connection, params AgentProposedRow[] rows) => new(connection, TestApp.Kunden.Ref, ["ID"], rows, "because");

    /// <summary>A connection released to agents with "Agents may act in the window", saved as the dialog does, and opened.</summary>
    private async Task<ConnectionScope> OpenAsync(string name, ConnectionKind? kind = null, bool readOnly = false)
    {
        var profile = TestApp.Profile(name, kind ?? ConnectionKind.Test) with { AgentAccess = AgentAccess.Schema, AgentUi = true };
        profile = readOnly ? profile with { ReadOnly = true } : profile;
        await _app.Connections.SaveAsync(profile, null, Ct);
        return await _app.OpenAsync(profile);
    }

    /// <summary>WP-112 (review): a request for a connection of another window is carried out there, by that window's shell.</summary>
    [Fact]
    public async Task A_request_for_a_connection_of_another_window_is_carried_out_there()
    {
        var other = _app.OpenWindow();
        await OpenAsync("ERP Dev", ConnectionKind.Dev);
        var profile = TestApp.Profile("ERP Test", ConnectionKind.Test) with { AgentAccess = AgentAccess.Schema, AgentUi = true };
        await _app.Connections.SaveAsync(profile, null, Ct);
        var test = await _app.OpenInAsync(other.Window, profile);
        var request = new AgentUiRequest(new AgentSqlRequest(test.Id, "SELECT 1 FROM dual", 1, 0));

        _app.Controller.HandleAgentRequest(request);
        await request.Answer;

        Assert.Single(other.State.Tabs.OfType<SqlTab>(), t => t.FromAgent);
        Assert.DoesNotContain(_app.Shell.Tabs, t => t.FromAgent);
    }

    [Fact]
    public async Task A_request_the_window_does_not_take_in_time_is_given_up_and_never_carried_out_later()
    {
        var time = new FakeTimeProvider();
        var inbox = new AgentUiInbox(time);
        var posted = 0;
        inbox.Received += () => Interlocked.Increment(ref posted);

        var late = inbox.OpenSqlAsync(new AgentSqlRequest(Guid.NewGuid(), "SELECT 1 FROM dual", 1, 0), Ct);
        await Wait.UntilAsync(() => Volatile.Read(ref posted) == 1, "the request was posted");
        time.Advance(AgentUiInbox.AnswerTime);

        Assert.Contains("did not take the request in time", (await Assert.ThrowsAsync<AgentException>(() => late)).Message, StringComparison.Ordinal);
        Assert.False(inbox.TryTake(out _));

        var taken = inbox.OpenSqlAsync(new AgentSqlRequest(Guid.NewGuid(), "SELECT 2 FROM dual", 1, 0), Ct);
        Assert.True(inbox.TryTake(out var request));
        Assert.True(request.Take());
        time.Advance(AgentUiInbox.AnswerTime); // taken: the window is at it, the tool keeps waiting
        request.Done("done");

        Assert.Equal("done", await taken);

        // Review M3: a tool cancelled before the window took its request – the window never carries it out.
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var cancelled = inbox.OpenSqlAsync(new AgentSqlRequest(Guid.NewGuid(), "SELECT 3 FROM dual", 1, 0), cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.False(inbox.TryTake(out _));
    }

    [Fact]
    public async Task Tabs_of_agents_open_marked_beside_the_user_s_tab_in_the_connection_s_active_workspace_and_at_most_five()
    {
        var test = await OpenAsync("ERP Test");
        var mine = new SqlTab(_app.WorkspaceOf(test).WorkspaceId, "SQL 1");
        _app.WorkspaceOf(test).Add(mine);
        _app.WorkspaceOf(test).Activate(mine);
        await OpenAsync("ERP Dev", ConnectionKind.Dev); // shown

        await Ask(new AgentTableRequest(test.Id, TestApp.Kunden.Ref, [new FilterCondition("ID", FilterOperator.Gt, ["10"])], [new SortSpec("ID", true)]));
        for (var i = 0; i < AgentToolbox.MaxAgentTabs - 1; i++)
        {
            Assert.Contains("nothing ran", await Ask(new AgentSqlRequest(test.Id, "UPDATE kunden SET name = 'x'", 1, 1)), StringComparison.Ordinal);
        }

        var tooMany = await Assert.ThrowsAsync<AgentException>(() => Ask(new AgentSqlRequest(test.Id, "SELECT 1 FROM dual", 1, 0)));

        var tabs = _app.WorkspaceOf(test).Tabs.Where(t => t != mine).ToList();
        Assert.All(tabs, t => Assert.True(t.FromAgent));
        // Review M3: mounted only once the user shows them – a visited tab reads at once on the workspace's session.
        Assert.All(tabs, t => Assert.False(t.Visited));
        Assert.Same(mine, _app.WorkspaceOf(test).ActiveTab); // E2E M3: the user may be typing there – not taken from them
        var table = Assert.Single(tabs.OfType<TableTab>());
        Assert.Equal(("ID", FilterOperator.Gt, "10"), table.AppliedFilters.Single() is var f ? (f.Column, f.Op, f.Values.Single()) : default);
        Assert.Equal("UPDATE kunden SET name = 'x'", tabs.OfType<SqlTab>().First().Text); // put there, never run
        Assert.Equal("ERP Dev", _app.Window.Shown?.Active.Profile?.Name); // the window stays where the user is
        Assert.Contains("5 tabs opened by agents", tooMany.Message, StringComparison.Ordinal);
    }

    /// <summary>Deep review 3.84.0 outside input, OA12; the window takes the toolbox's numbers and never reads the text (code review R23, 1).</summary>
    [Fact]
    public async Task The_notice_of_an_agent_s_sql_counts_its_statements()
    {
        var test = await OpenAsync("ERP Test");

        await Ask(new AgentSqlRequest(test.Id, "SELECT * FROM kunden;DELETE FROM kunden", Statements: 7, NotQueries: 3));
        var both = _app.Shell.Notice?.Text;
        await Ask(new AgentSqlRequest(test.Id, "SELECT * FROM kunden", 1, 0));

        Assert.Contains(TextFormat.Format(ShellText.Agent_OpenedSqlStatements, "ERP Test", "Agent 1", 7, 3), both, StringComparison.Ordinal);
        Assert.Contains(TextFormat.Format(ShellText.Agent_OpenedSql, "ERP Test", "Agent 2"), _app.Shell.Notice?.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_accepted_proposal_becomes_pending_changes_of_the_table_s_tab_and_a_rejected_one_nothing()
    {
        _app.KundenDetails = Kunden;
        var scope = await OpenAsync("ERP Test");
        _app.ByKeys = (_, _, _) => [Row(7, "Alt"), Row(9, "Weg")];
        var proposal = Proposal(scope.Id,
            new AgentProposedRow(AgentChangeKind.Update, ["7"], [new AgentProposedValue("NAME", "Neu")]),
            new AgentProposedRow(AgentChangeKind.Insert, null, [new AgentProposedValue("ID", "8"), new AgentProposedValue("NAME", null)]),
            new AgentProposedRow(AgentChangeKind.Delete, ["9"], []));

        await Ask(proposal);
        Lifecycle.RejectAgentProposal();
        Assert.Empty(_app.WorkspaceOf(scope).TableTabs);

        // Review M3: right after an answer the next proposal waits – a click meant for the last one must not take it.
        Assert.Contains("moments ago", (await Assert.ThrowsAsync<AgentException>(() => Ask(proposal))).Message, StringComparison.Ordinal);
        _app.Time.Advance(WorkspaceLifecycle.AgentProposalPause);
        await Ask(proposal);
        Assert.Equal(proposal, Lifecycle.AgentProposal?.Proposal);
        await Lifecycle.AcceptAgentProposalAsync();

        var tab = Assert.Single(_app.WorkspaceOf(scope).TableTabs);
        var operations = tab.Changes!.PendingOperations();
        Assert.Equal([OperationKind.Insert, OperationKind.Update, OperationKind.Delete], operations.Select(o => o.Kind).Order());
        Assert.Equal("Neu", operations.Single(o => o.Kind == OperationKind.Update).Values[1]);
        var inserted = operations.Single(o => o.Kind == OperationKind.Insert).Values;
        Assert.Equal(8m, inserted[0]);
        Assert.True(inserted.TryGetValue(1, out var name) && name is null); // the dialog said "NAME = NULL": no default instead
        Assert.Null(Lifecycle.AgentProposal);
        Assert.Empty(_app.Editors.SelectMany(e => e.Actions)); // nothing written: that stays with the user
    }

    /// <summary>
    /// The changes are laid over the table's grid, which reads anew: a value being typed in its own window was gone. The proposal stays until
    /// it is finished; typed only while the rows are read, it is not applied.
    /// </summary>
    [Fact]
    public async Task An_accepted_proposal_waits_for_a_value_typed_in_the_table_s_own_window()
    {
        _app.KundenDetails = Kunden;
        var scope = await OpenAsync("ERP Test");
        var table = _app.Shell.OpenTable(TestApp.Kunden)!;
        var typing = true;
        _app.Shell.ShowInOwnWindow(table)!.Typing = () => Task.FromResult(typing);
        _app.ByKeys = (_, _, _) => [Row(9, "Weg")];
        await Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Delete, ["9"], [])));

        await Lifecycle.AcceptAgentProposalAsync();
        Assert.NotNull(Lifecycle.AgentProposal);

        typing = false;
        _app.ByKeys = (_, _, _) =>
        {
            typing = true;
            return [Row(9, "Weg")];
        };
        await Lifecycle.AcceptAgentProposalAsync();
        Assert.Null(Lifecycle.AgentProposal);
        Assert.Equal(0, table.Changes?.PendingCount ?? 0);
        Assert.Contains(TextFormat.Format(ShellText.Pending_ValueTyped, table.Caption), _app.Shell.Notice!.Warnings);
    }

    /// <summary>
    /// Deep review 3.84.0 write path, C: the table's own window is asked last whether a value is typed there. Locked meanwhile, or with a
    /// change of the user's own by then, the workspace takes no proposal. Nor does another one if it was closed – no read runs any more that
    /// closing would ask about (backlog R10, C2).
    /// </summary>
    [Theory]
    [InlineData("locked")]
    [InlineData("changed")]
    [InlineData("closed")]
    public async Task A_proposal_is_not_applied_to_a_workspace_that_changed_while_its_window_was_asked(string meanwhile)
    {
        _app.KundenDetails = Kunden;
        // On a read-only connection a closed workspace is refused as locked before its tab is looked for.
        var scope = await OpenAsync("ERP Test", readOnly: meanwhile != "closed");
        await scope.Workspaces.CreateAsync("Zweiter"); // the last one could not be closed
        _app.Pump();
        if (meanwhile != "closed")
        {
            await Lifecycle.UnlockAsync(scope.Workspaces.Active!.Id);
        }

        var table = _app.Shell.OpenTable(TestApp.Kunden)!;
        table.TrackerFor(Kunden, _app.Editing.GateOf(table.WorkspaceId));
        _app.ByKeys = (_, _, _) => [Row(9, "Weg")];
        await Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Delete, ["9"], [])));
        var asked = 0;
        _app.Shell.ShowInOwnWindow(table)!.Typing = async () =>
        {
            if (++asked == 2) // the first time before the rows are read
            {
                switch (meanwhile)
                {
                    case "locked":
                        await scope.Workspaces.LockAsync(table.WorkspaceId, Ct);
                        break;
                    case "changed":
                        table.Changes!.AddRow();
                        break;
                    default:
                        await Lifecycle.CloseWorkspaceAsync(table.WorkspaceId);
                        _app.Pump();
                        break;
                }
            }

            return false;
        };
        await Lifecycle.AcceptAgentProposalAsync();

        Assert.Equal(2, asked);
        Assert.DoesNotContain(table.Changes?.PendingOperations() ?? [], o => o.Kind == OperationKind.Delete);
        Assert.Equal(meanwhile == "closed" ? 1 : 2, _app.Shell.AllWorkspaces.Count());
        Assert.DoesNotContain(_app.Shell.AllWorkspaces.SelectMany(w => w.TableTabs), t => t != table);
        Assert.NotEqual(TextFormat.Plural(1, ShellText.AgentProposal_AppliedOne, ShellText.AgentProposal_AppliedOther, TestApp.Kunden.DisplayName), _app.Shell.Notice?.Text);
    }

    /// <summary>
    /// All or none. Review M3: a failed proposal left an undo step (Ctrl+Z brought half of it back), and a column dropped since
    /// the proposal threw half-way.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_proposal_that_does_not_fit_any_more_changes_nothing_and_leaves_nothing_to_undo(bool columnGone)
    {
        _app.KundenDetails = Kunden;
        var scope = await OpenAsync("ERP Test");
        _app.ByKeys = (_, _, _) => [Row(7, "Alt")];

        await Ask(Proposal(scope.Id,
            new AgentProposedRow(AgentChangeKind.Update, ["7"], [new AgentProposedValue("NAME", "Neu")]),
            new AgentProposedRow(AgentChangeKind.Insert, null, [new AgentProposedValue("ID", "8")]),
            columnGone
                ? new AgentProposedRow(AgentChangeKind.Insert, null, [new AgentProposedValue("ID", "10"), new AgentProposedValue("ORT", "Bonn")])
                : new AgentProposedRow(AgentChangeKind.Delete, ["9"], [])));
        await Lifecycle.AcceptAgentProposalAsync();

        Assert.Equal(ShellText.AgentProposal_NotApplied, _app.Shell.Notice?.Text);
        var tabs = _app.WorkspaceOf(scope).TableTabs;
        if (columnGone)
        {
            Assert.Empty(tabs);
            return;
        }

        var tracker = Assert.Single(tabs).Changes!;
        Assert.Equal(0, tracker.PendingCount);
        Assert.Empty(tracker.UndoEdit());
        Assert.Equal(0, tracker.PendingCount);
    }

    /// <summary>
    /// The checks of the grid count for a proposal too (a value too long, a key its column no longer takes): what is wrong is named row by
    /// row, and the row that would fit is not taken either.
    /// </summary>
    [Fact]
    public async Task A_value_the_grid_would_refuse_keeps_the_whole_proposal_from_being_taken()
    {
        _app.KundenDetails = Kunden;
        var scope = await OpenAsync("ERP Test");
        IReadOnlyList<IReadOnlyList<object>>? asked = null;
        _app.ByKeys = (_, _, keys) =>
        {
            asked = keys;
            return [Row(7, "Alt")];
        };

        await Ask(Proposal(scope.Id,
            new AgentProposedRow(AgentChangeKind.Update, ["7"], [new AgentProposedValue("NAME", new string('x', 51))]),
            new AgentProposedRow(AgentChangeKind.Delete, ["neun"], []),
            new AgentProposedRow(AgentChangeKind.Insert, null, [new AgentProposedValue("ID", "acht")]),
            new AgentProposedRow(AgentChangeKind.Insert, null, [new AgentProposedValue("ID", "10")])));
        await Lifecycle.AcceptAgentProposalAsync();

        Assert.Equal([7m], Assert.Single(asked!)); // the key that is no number is not asked for
        Assert.Equal(ShellText.AgentProposal_NotApplied, _app.Shell.Notice?.Text);
        Assert.Collection(_app.Shell.Notice!.Warnings,
            w => Assert.StartsWith("7 · NAME: ", w, StringComparison.Ordinal),
            w => Assert.Equal(TextFormat.Format(ShellText.AgentProposal_RowGone, "neun"), w),
            w => Assert.StartsWith("ID: ", w, StringComparison.Ordinal));
        var tracker = Assert.Single(_app.WorkspaceOf(scope).TableTabs).Changes!;
        Assert.Equal(0, tracker.PendingCount);
        Assert.Empty(tracker.UndoEdit());
    }

    /// <summary>The rows could not be read: the user hears why, and nothing is opened or pending.</summary>
    [Fact]
    public async Task A_proposal_whose_rows_cannot_be_read_says_why_and_changes_nothing()
    {
        _app.KundenDetails = Kunden;
        var scope = await OpenAsync("ERP Test");
        _app.ByKeys = (_, _, _) => throw new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942");
        await Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Delete, ["9"], [])));

        await Lifecycle.AcceptAgentProposalAsync();

        Assert.Contains("ORA-00942", string.Join("\n", [_app.Shell.Notice?.Text, .. _app.Shell.Notice?.Warnings ?? [], _app.Shell.ErrorDetails?.Message]), StringComparison.Ordinal);
        Assert.Empty(_app.WorkspaceOf(scope).TableTabs);
        Assert.Null(Lifecycle.AgentProposal);
        Assert.Empty(_app.Shell.BackgroundReads.Running);
    }

    /// <summary>
    /// The workspace the proposal was for is closed – before the user accepts, or while the rows are read, which closing asks about and
    /// then stops (backlog R10, C2): nothing lands in another workspace of the connection, and the user is told.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_proposal_whose_workspace_was_closed_lands_nowhere_else(bool whileReading)
    {
        _app.KundenDetails = Kunden;
        var scope = await OpenAsync("ERP Test");
        var first = scope.Workspaces.Active!.Id;
        var second = (await scope.Workspaces.CreateAsync("Zweiter")).Id;
        _app.Pump();
        await Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Delete, ["9"], [])));
        Assert.Equal(second, Lifecycle.AgentProposal!.WorkspaceId);
        using var arrived = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim(!whileReading);
        _app.ByKeys = (_, _, _) =>
        {
            arrived.Set();
            release.Wait(Ct);
            return [Row(9, "Weg")];
        };

        var accepting = whileReading ? Lifecycle.AcceptAgentProposalAsync() : Task.CompletedTask;
        if (whileReading)
        {
            await Wait.UntilAsync(() => arrived.IsSet, "the rows are being read");
        }

        await Lifecycle.CloseWorkspaceAsync(second);
        if (whileReading)
        {
            var closing = Lifecycle.StopExportsAsync();
            release.Set(); // the rows come although the read was cancelled
            await closing;
            await accepting;
        }
        else
        {
            _app.Pump();
            await Lifecycle.AcceptAgentProposalAsync();
        }

        _app.Pump();

        var left = Assert.Single(_app.Shell.AllWorkspaces);
        Assert.Equal(first, left.WorkspaceId);
        Assert.Empty(left.Tabs);
        Assert.Null(Lifecycle.AgentProposal);
        Assert.Equal(whileReading ? ShellText.AgentProposal_NotApplied : ShellText.AgentProposal_Gone, _app.Shell.Notice?.Text);
        Assert.Equal(whileReading ? [ShellText.AgentProposal_Cancelled] : [], _app.Shell.Notice?.Warnings);
    }

    /// <summary>Accepting asks the table's own window first: a second click meanwhile takes the proposal no second time.</summary>
    [Fact]
    public async Task Two_clicks_on_accept_take_the_proposal_once()
    {
        _app.KundenDetails = Kunden;
        var scope = await OpenAsync("ERP Test");
        var table = _app.Shell.OpenTable(TestApp.Kunden)!;
        var answer = new TaskCompletionSource<bool>();
        _app.Shell.ShowInOwnWindow(table)!.Typing = () => answer.Task;
        await Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Insert, null, [new AgentProposedValue("ID", "10")])));

        var clicks = new[] { Lifecycle.AcceptAgentProposalAsync(), Lifecycle.AcceptAgentProposalAsync() };
        answer.SetResult(false);
        await Task.WhenAll(clicks);

        Assert.Equal(1, table.Changes!.PendingCount);
        // The second is not refused over the changes of the first either: the user would read that nothing was taken.
        Assert.Equal(TextFormat.Plural(1, ShellText.AgentProposal_AppliedOne, ShellText.AgentProposal_AppliedOther, TestApp.Kunden.DisplayName), _app.Shell.Notice?.Text);
    }

    /// <summary>
    /// Review M3: a CHAR(n) key comes blank-padded from the read – the agent's "AB" found no row. Second review: a TIMESTAMP(9)
    /// key is read with all its digits (the row's value is a DateTime) – matched by the row's key, not its values.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_proposal_finds_its_row_by_a_key_as_the_read_returns_it(bool timestamp)
    {
        var at = new DateTime(2026, 12, 4, 10, 0, 0).AddTicks(1_234_567);
        object keyValue = timestamp ? PreciseTimestamp.Of(at) : "AB   ";
        object rowValue = timestamp ? at : "AB   ";
        _app.KundenDetails = new TableDetails(
            TestApp.Kunden,
            [
                timestamp ? new ColumnInfo("ID", "TIMESTAMP(9)", null, false, null, 9, false, false, null, 1) : new ColumnInfo("ID", "CHAR", 5, false, null, null, false, false, null, 1),
                new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2),
            ],
            ["ID"], [], false);
        var scope = await OpenAsync("ERP Test");
        IReadOnlyList<IReadOnlyList<object>>? asked = null;
        _app.ByKeys = (_, _, keys) =>
        {
            asked = keys;
            return [new RowData(new RowKey.PrimaryKey([keyValue]), [rowValue, "Alt"])];
        };

        await Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Update, [timestamp ? "2026-12-04 10:00:00.1234567" : "AB"], [new AgentProposedValue("NAME", "Neu")])));
        await Lifecycle.AcceptAgentProposalAsync();

        Assert.Equal(1, Assert.Single(_app.WorkspaceOf(scope).TableTabs).Changes!.PendingCount);
        Assert.Equal(keyValue, Assert.Single(Assert.Single(asked!)));
    }

    /// <summary>
    /// Review M3: reading the rows of an accepted proposal ends after <see cref="WorkspaceLifecycle.AgentProposalReadTime"/>; rows
    /// that come later are not taken (second review: the read may not hear the cancel). WP-101: the limit cancels the read like
    /// the status bar's button – a read that does not answer then offers to disconnect the workspace's session there.
    /// </summary>
    [Fact]
    public async Task Rows_that_take_longer_than_the_time_limit_are_not_taken()
    {
        _app.KundenDetails = Kunden;
        var scope = await OpenAsync("ERP Test");
        using var arrived = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _app.ByKeys = (_, _, _) =>
        {
            arrived.Set();
            release.Wait(Ct);
            return [Row(9, "Weg")];
        };
        await Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Delete, ["9"], [])));

        var accepting = Lifecycle.AcceptAgentProposalAsync();
        await Wait.UntilAsync(() => arrived.IsSet, "the rows are being read");
        Assert.Single(_app.Shell.BackgroundReads.Running); // shown in the status bar with "Cancel"
        _app.Time.Advance(WorkspaceLifecycle.AgentProposalReadTime);
        var read = Assert.Single(_app.Shell.BackgroundReads.Running);
        Assert.NotNull(read.CancelledAt);
        Assert.True(_app.Shell.BackgroundReads.StuckIn(read) > TimeSpan.Zero);
        _app.Time.Advance(SessionWaits.CancelGrace);
        Assert.True(_app.Shell.BackgroundReads.StuckIn(read) <= TimeSpan.Zero);
        release.Set();
        await accepting;

        Assert.Empty(_app.WorkspaceOf(scope).TableTabs);
        Assert.Empty(_app.Shell.BackgroundReads.Running);
        Assert.Equal(ShellText.AgentProposal_NotApplied, _app.Shell.Notice?.Text);
        Assert.Contains(TextFormat.Format(ShellText.AgentProposal_TookTooLong, "30"), _app.Shell.Notice?.Warnings ?? [], StringComparer.Ordinal);
    }

    /// <summary>Review M3: "Agents may act in the window" turned off, or the connection saved as Prod, while the dialog waited.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_proposal_accepted_after_the_connection_withdrew_the_window_changes_nothing(bool prod)
    {
        _app.KundenDetails = Kunden;
        var scope = await OpenAsync("ERP Test");
        await Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Delete, ["9"], [])));
        var saved = _app.Connections.Profiles.Single(p => p.Id == scope.Active.Profile!.Id);
        await _app.Connections.SaveAsync(prod ? saved with { Kind = ConnectionKind.Prod } : saved with { AgentUi = false }, null, Ct);

        await Lifecycle.AcceptAgentProposalAsync();

        Assert.Empty(_app.WorkspaceOf(scope).TableTabs);
        Assert.Contains(ShellText.AgentProposal_Withdrawn, _app.Shell.Notice?.Warnings ?? [], StringComparer.Ordinal);
    }

    /// <summary>Review M3: a request taken by the window must be answered also when the window fails on it, or the tool waits.</summary>
    [Fact]
    public async Task A_request_the_window_fails_on_is_refused_without_details()
    {
        var scope = await OpenAsync("ERP Test");

        var refused = await Assert.ThrowsAsync<AgentException>(() => Ask(new AgentTableRequest(scope.Id, TestApp.Kunden.Ref, null!, [])));

        Assert.StartsWith("FerretSharp could not carry out the request", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_app.WorkspaceOf(scope).Tabs, t => t.FromAgent);
    }

    /// <summary>Review M3: the switch withdrawn in the dialog applies to the next request at once.</summary>
    [Fact]
    public async Task A_request_after_the_switch_was_turned_off_is_refused()
    {
        var scope = await OpenAsync("ERP Test");
        var saved = _app.Connections.Profiles.Single(p => p.Id == scope.Id);
        await _app.Connections.SaveAsync(saved with { AgentUi = false }, null, Ct);

        var refused = await Assert.ThrowsAsync<AgentException>(() => Ask(new AgentSqlRequest(scope.Id, "SELECT 1 FROM dual", 1, 0)));

        Assert.Contains("no longer lets agents act in the window", refused.Message, StringComparison.Ordinal);
    }

    public enum Blocker { LockedProd, LockedTest, PendingWork, Writing, OtherProposal, Disconnected }

    [Theory]
    [InlineData(Blocker.LockedProd)]
    [InlineData(Blocker.LockedTest)]
    [InlineData(Blocker.PendingWork)]
    [InlineData(Blocker.Writing)]
    [InlineData(Blocker.OtherProposal)]
    [InlineData(Blocker.Disconnected)]
    public async Task A_proposal_is_refused_where_it_could_not_be_taken(Blocker blocker)
    {
        _app.KundenDetails = Kunden;
        var scope = await OpenAsync("ERP", blocker == Blocker.LockedProd ? ConnectionKind.Prod : ConnectionKind.Test, readOnly: blocker == Blocker.LockedTest);
        if (blocker == Blocker.PendingWork)
        {
            _app.AddPendingWork(scope);
        }

        using var writing = blocker == Blocker.Writing ? _app.Editing.TryBegin(scope.Workspaces.Active!.Id, WorkKind.Write).Run : null;
        if (blocker == Blocker.OtherProposal)
        {
            await Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Delete, ["8"], [])));
        }
        else if (blocker == Blocker.Disconnected)
        {
            await scope.Active.DisconnectAsync();
        }

        var refused = await Assert.ThrowsAsync<AgentException>(() =>
            Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Delete, ["9"], []))));

        // One already shown stays what it is: the user is reading it.
        Assert.Equal(blocker == Blocker.OtherProposal ? ["8"] : null, Lifecycle.AgentProposal?.Proposal.Rows.Single().Key);
        // English for the agent also from the UI thread (E2E M3: the tests run in German, as the window did).
        Assert.StartsWith(blocker switch
        {
            Blocker.LockedProd => "propose_changes is not available on Prod",
            Blocker.LockedTest => "The workspace is read-only (locked)",
            Blocker.Writing => "The workspace is writing right now",
            Blocker.OtherProposal => "Another proposal is waiting for the user's answer",
            Blocker.Disconnected => "The connection is no longer connected in the window",
            _ => "The workspace has pending changes of the user's own",
        }, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>ui-statements.md: the user may start other work while the proposal waits – accepting checks again.</summary>
    [Fact]
    public async Task Pending_work_started_while_the_proposal_waits_keeps_it_from_being_taken()
    {
        _app.KundenDetails = Kunden;
        var scope = await OpenAsync("ERP Test");
        await Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Delete, ["9"], [])));
        var own = _app.AddPendingWork(scope);

        await Lifecycle.AcceptAgentProposalAsync();

        Assert.Equal(1, own.Changes!.PendingCount);
        Assert.Contains(ShellText.AgentProposal_HasPending, _app.Shell.Notice?.Warnings ?? [], StringComparer.Ordinal);
    }

    public enum Meanwhile { Locked, SwitchOff, PendingWork, StructureChanged }

    /// <summary>
    /// Review 3.75.0, C2: reading the rows takes a while – what happens meanwhile is checked again after the read (locked, the
    /// switch turned off, own pending work started, the table's tab holding another structure); else the proposal would land.
    /// </summary>
    [Theory]
    [InlineData(Meanwhile.Locked)]
    [InlineData(Meanwhile.SwitchOff)]
    [InlineData(Meanwhile.PendingWork)]
    [InlineData(Meanwhile.StructureChanged)]
    public async Task What_changed_while_the_rows_were_read_keeps_the_proposal_from_being_taken(Meanwhile meanwhile)
    {
        _app.KundenDetails = Kunden;
        // Only a read-only connection locks again (unlocked first, as the user would to edit).
        var scope = await OpenAsync("ERP Test", readOnly: meanwhile == Meanwhile.Locked);
        if (meanwhile == Meanwhile.Locked)
        {
            await Lifecycle.UnlockAsync(scope.Workspaces.Active!.Id);
        }

        using var arrived = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _app.ByKeys = (_, _, _) =>
        {
            arrived.Set();
            release.Wait(Ct);
            return [Row(9, "Weg")];
        };
        await Ask(Proposal(scope.Id, new AgentProposedRow(AgentChangeKind.Delete, ["9"], [])));

        var accepting = Lifecycle.AcceptAgentProposalAsync();
        await Wait.UntilAsync(() => arrived.IsSet, "the rows are being read");
        var workspace = _app.WorkspaceOf(scope);
        TableTab? other = null;
        switch (meanwhile)
        {
            case Meanwhile.Locked:
                await Lifecycle.LockAsync(workspace.WorkspaceId);
                Assert.False(scope.Workspaces.IsWritable(workspace.WorkspaceId));
                break;
            case Meanwhile.SwitchOff:
                var saved = _app.Connections.Profiles.Single(p => p.Id == scope.Id);
                await _app.Connections.SaveAsync(saved with { AgentUi = false }, null, Ct);
                break;
            case Meanwhile.PendingWork:
                other = _app.AddPendingWork(scope);
                break;
            case Meanwhile.StructureChanged:
                other = new TableTab(workspace.WorkspaceId, TestApp.Kunden);
                other.TrackerFor(
                    new TableDetails(TestApp.Kunden, [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1)], ["ID"], [], false),
                    _app.Editing.GateOf(workspace.WorkspaceId));
                workspace.Add(other);
                break;
        }

        release.Set();
        await accepting;

        Assert.Equal(ShellText.AgentProposal_NotApplied, _app.Shell.Notice?.Text);
        Assert.Contains(meanwhile switch
        {
            Meanwhile.Locked => DataText.WorkspaceReadOnlyUnlockToEdit,
            Meanwhile.SwitchOff => ShellText.AgentProposal_Withdrawn,
            Meanwhile.PendingWork => ShellText.AgentProposal_HasPending,
            _ => ShellText.Restore_StructureChanged,
        }, _app.Shell.Notice?.Warnings ?? [], StringComparer.Ordinal);
        Assert.Equal(meanwhile == Meanwhile.PendingWork ? 1 : 0, other?.Changes!.PendingCount ?? 0);
        Assert.DoesNotContain(_app.WorkspaceOf(scope).TableTabs, t => t != other && t.Changes is { PendingCount: > 0 });
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
