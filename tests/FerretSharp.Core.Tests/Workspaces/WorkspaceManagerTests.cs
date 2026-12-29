using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Tests.Connections;
using FerretSharp.Testing;
using FerretSharp.Core.Workspaces;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FerretSharp.Core.Tests.Workspaces;

public sealed class WorkspaceManagerTests
{
    private readonly InMemoryWorkspaceStore _store = new();
    private readonly InMemorySecretStore _secrets = new();
    private readonly IDatabaseConnector _connector = Substitute.For<IDatabaseConnector>();
    private readonly CountingTimeProvider _time = new(new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero));
    private readonly List<(string Action, IDatabaseConnection Connection)> _opened = [];
    private readonly ConnectionProfile _profile = TestProfiles.HostPort();
    private readonly WorkspaceManager _manager;

    public WorkspaceManagerTests()
    {
        _secrets.SetPassword(_profile.Id, "pw");
        _connector.Opens(action =>
        {
            var connection = Substitute.For<IDatabaseConnection>();
            connection.Data.Returns(Substitute.For<IDataAccess>());
            _opened.Add((action, connection));
            return connection;
        });
        _manager = new WorkspaceManager(_store, new ConnectionManager(Substitute.For<IConnectionStore>(), _secrets), _connector, _time);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Workspace Stored(string name, bool isOpen = true, int order = 0, int minutesAgo = 0)
    {
        var workspace = new Workspace(Guid.NewGuid(), _profile.Id, name)
        {
            IsOpen = isOpen,
            Order = order,
            LastActive = _time.GetUtcNow().AddMinutes(-minutesAgo),
        };
        _store.Saved[workspace.Id] = workspace;
        return workspace;
    }

    private static TabState Tab(string table) => new(new TableRef("APP", table), TabMode.Data, [], [], []);

    [Fact]
    public async Task First_attach_creates_and_saves_workspace_1()
    {
        await _manager.AttachAsync(_profile, Ct);

        var workspace = Assert.Single(_manager.Open);
        Assert.Equal("Workspace 1", workspace.Name);
        Assert.Equal(_profile.Id, workspace.ConnectionId);
        Assert.Same(workspace, _manager.Active);
        Assert.Equal(workspace, _store.Saved[workspace.Id]);
        Assert.Empty(_opened); // sessions open on first use
    }

    [Fact]
    public async Task Attach_activates_the_most_recently_active_open_workspace_and_orders_the_bar()
    {
        var older = Stored("A", order: 0, minutesAgo: 10);
        var recent = Stored("B", order: 1, minutesAgo: 1);
        Stored("Closed", isOpen: false, minutesAgo: 0);
        var foreign = new Workspace(Guid.NewGuid(), Guid.NewGuid(), "Other connection");
        _store.Saved[foreign.Id] = foreign;

        await _manager.AttachAsync(_profile, Ct);

        Assert.Equal(["A", "B"], _manager.Open.Select(w => w.Name));
        Assert.Equal(recent.Id, _manager.Active!.Id);
        Assert.Equal(["Closed"], _manager.Closed.Select(w => w.Name));
        Assert.NotEqual(older.Id, _manager.Active.Id);
    }

    [Fact]
    public async Task Attach_without_open_workspace_reopens_the_most_recent_one()
    {
        Stored("Old", isOpen: false, minutesAgo: 60);
        var recent = Stored("Recent", isOpen: false, minutesAgo: 5);

        await _manager.AttachAsync(_profile, Ct);

        Assert.Equal(recent.Id, Assert.Single(_manager.Open).Id);
        Assert.True(_store.Saved[recent.Id].IsOpen);
        Assert.Equal(["Old"], _manager.Closed.Select(w => w.Name));
    }

    [Fact]
    public async Task Attach_reports_unreadable_files()
    {
        _store.LoadErrors.Add("x.json ist kein gültiges Workspace-JSON");

        await _manager.AttachAsync(_profile, Ct);

        Assert.Single(_manager.LoadErrors);
    }

    [Fact]
    public async Task Create_picks_the_next_free_name_activates_and_saves()
    {
        await _manager.AttachAsync(_profile, Ct);

        var second = await _manager.CreateAsync();
        var named = await _manager.CreateAsync("  Bug 3711 ");

        Assert.Equal("Workspace 2", second.Name);
        Assert.Equal("Bug 3711", named.Name);
        Assert.Equal(["Workspace 1", "Workspace 2", "Bug 3711"], _manager.Open.Select(w => w.Name));
        Assert.Equal(named.Id, _manager.Active!.Id);
        Assert.True(_store.Saved.ContainsKey(named.Id));
        await Assert.ThrowsAsync<ArgumentException>(() => _manager.CreateAsync("   "));
    }

    [Fact]
    public async Task Each_workspace_gets_its_own_session_named_after_it()
    {
        await _manager.AttachAsync(_profile, Ct);
        var first = _manager.Active!;
        var second = await _manager.CreateAsync("Bug 3711");

        var data1 = await _manager.GetDataAsync(first.Id, Ct);
        var data1Again = await _manager.GetDataAsync(first.Id, Ct);
        var data2 = await _manager.GetDataAsync(second.Id, Ct);

        Assert.Same(data1, data1Again);
        Assert.NotSame(data1, data2);
        Assert.Equal(["Workspace 1", "Bug 3711"], _opened.Select(o => o.Action));
        await _connector.Received(2).OpenAsync(_profile, "pw", Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_session_tag_finds_its_open_workspace()
    {
        await _manager.AttachAsync(_profile, Ct);
        var first = _manager.Active!;
        var second = await _manager.CreateAsync("Bug 3711");
        Assert.Null(_manager.SessionTagOf(second.Id)); // no session yet

        await _manager.GetDataAsync(first.Id, Ct);
        await _manager.GetDataAsync(second.Id, Ct);
        _opened[0].Connection.SessionTag.Returns("FerretSharp aaa");
        _opened[1].Connection.SessionTag.Returns("FerretSharp bbb");

        Assert.Equal("FerretSharp bbb", _manager.SessionTagOf(second.Id));
        Assert.Same(second, _manager.FindBySessionTag("FerretSharp bbb"));
        Assert.Same(first, _manager.FindBySessionTag("FerretSharp aaa"));
        Assert.Null(_manager.FindBySessionTag("FerretSharp ccc"));
        Assert.Null(_manager.FindBySessionTag(null));
        Assert.Null(_manager.FindBySessionTag(""));
    }

    [Fact]
    public async Task Sessions_of_a_read_only_profile_are_locked_others_not()
    {
        var locked = _profile with { Id = Guid.NewGuid(), ReadOnly = true };
        _secrets.SetPassword(locked.Id, "pw");

        await _manager.AttachAsync(_profile, Ct);
        await _manager.GetDataAsync(_manager.Active!.Id, Ct);
        await _manager.AttachAsync(locked, Ct);
        await _manager.GetDataAsync(_manager.Active!.Id, Ct);

        await _opened[0].Connection.DidNotReceive().UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());
        await _opened[1].Connection.Received(1).UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Unlocking_affects_only_that_workspace_and_its_open_session()
    {
        var locked = _profile with { ReadOnly = true };
        await _manager.AttachAsync(locked, Ct);
        var first = _manager.Active!.Id;
        var second = (await _manager.CreateAsync()).Id;
        await _manager.GetDataAsync(first, Ct);

        await _manager.UnlockAsync(first, Ct);

        Assert.True(_manager.IsWritable(first));
        Assert.True(_manager.IsUnlocked(first));
        Assert.False(_manager.IsWritable(second));
        await _opened[0].Connection.Received(1).StopReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());

        await _manager.GetDataAsync(second, Ct);
        await _opened[1].Connection.Received(1).UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_unlocked_workspace_opens_its_session_without_the_lock()
    {
        await _manager.AttachAsync(_profile with { ReadOnly = true }, Ct);
        var id = _manager.Active!.Id;

        await _manager.UnlockAsync(id, Ct); // opens the session

        var connection = Assert.Single(_opened).Connection;
        await connection.DidNotReceive().UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Locking_again_locks_the_session_but_not_with_a_writing_transaction_open()
    {
        await _manager.AttachAsync(_profile with { ReadOnly = true }, Ct);
        var id = _manager.Active!.Id;
        await _manager.UnlockAsync(id, Ct);
        var connection = Assert.Single(_opened).Connection;
        connection.Transaction.Returns(new TransactionInfo(TransactionMode.ReadWrite, _time.GetUtcNow()));

        await Assert.ThrowsAsync<RefusedException>(() => _manager.LockAsync(id, Ct));
        Assert.True(_manager.IsWritable(id));

        connection.Transaction.Returns(TransactionInfo.None);
        await _manager.LockAsync(id, Ct);

        Assert.False(_manager.IsWritable(id));
        await connection.Received(1).UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// R4a: a statement that began writing between the check and the lock made the session refuse; the workspace was
    /// already marked locked, though its session could still write.
    /// </summary>
    [Fact]
    public async Task A_lock_the_session_refuses_leaves_the_workspace_unlocked()
    {
        await _manager.AttachAsync(_profile with { ReadOnly = true }, Ct);
        var id = _manager.Active!.Id;
        await _manager.UnlockAsync(id, Ct);
        var connection = Assert.Single(_opened).Connection;
        connection.Transaction.Returns(TransactionInfo.None); // what the check sees; the statement begins writing right after
        connection.UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(new RefusedException("Transaktion offen")));

        await Assert.ThrowsAsync<RefusedException>(() => _manager.LockAsync(id, Ct));

        Assert.True(_manager.IsWritable(id));
        Assert.Single(_opened); // the session stays
    }

    /// <summary>
    /// Review 3.54.0, C4: locking again failed on the database (lost, cancelled) – kept, the workspace would count as locked
    /// with a session that has no read-only transaction, and on Prod only the UI would stop writes. It goes, the next use
    /// opens a locked one.
    /// </summary>
    [Fact]
    public async Task A_session_that_cannot_be_locked_again_is_dropped_and_the_next_use_opens_a_locked_one()
    {
        await _manager.AttachAsync(_profile with { ReadOnly = true }, Ct);
        var id = _manager.Active!.Id;
        await _manager.UnlockAsync(id, Ct);
        var first = Assert.Single(_opened).Connection;
        first.Transaction.Returns(TransactionInfo.None);
        first.UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(new DatabaseException("weg", "ORA-03113")));

        await Assert.ThrowsAsync<DatabaseException>(() => _manager.LockAsync(id, Ct));

        await first.Received(1).DisposeAsync();
        await _manager.GetDataAsync(id, Ct);
        Assert.Equal(2, _opened.Count);
        await _opened[1].Connection.Received(1).UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());
        Assert.False(_manager.IsWritable(id));
    }

    [Fact]
    public async Task Resetting_the_session_closes_it_and_the_next_use_opens_a_new_one_still_unlocked()
    {
        await _manager.AttachAsync(_profile with { ReadOnly = true }, Ct);
        var id = _manager.Active!.Id;
        await _manager.UnlockAsync(id, Ct);
        var first = Assert.Single(_opened).Connection;
        var changed = 0;
        _manager.Changed += () => changed++;

        await _manager.ResetSessionAsync(id);

        await first.Received(1).DisposeAsync();
        Assert.Null(_manager.TransactionOf(id));
        Assert.True(_manager.IsUnlocked(id));
        Assert.True(changed > 0);

        await _manager.GetDataAsync(id, Ct);
        Assert.Equal(2, _opened.Count);
        await _opened[1].Connection.DidNotReceive().UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Resetting_leaves_the_other_workspaces_sessions_alone()
    {
        await _manager.AttachAsync(_profile, Ct);
        var first = _manager.Active!.Id;
        var second = (await _manager.CreateAsync()).Id;
        await _manager.GetDataAsync(first, Ct);
        await _manager.GetDataAsync(second, Ct);

        await _manager.ResetSessionAsync(second);
        await _manager.ResetSessionAsync(second); // nothing open any more: nothing to do

        await _opened[0].Connection.DidNotReceive().DisposeAsync();
        await _opened[1].Connection.Received(1).DisposeAsync();
        Assert.Single(_manager.OpenSessions());
    }

    [Fact]
    public async Task Disconnecting_or_closing_the_workspace_locks_it_again()
    {
        var locked = _profile with { ReadOnly = true };
        await _manager.AttachAsync(locked, Ct);
        var first = _manager.Active!.Id;
        var second = (await _manager.CreateAsync()).Id;
        await _manager.UnlockAsync(first, Ct);
        await _manager.UnlockAsync(second, Ct);

        await _manager.CloseAsync(second);
        await _manager.ReopenAsync(second);
        Assert.False(_manager.IsWritable(second));

        await _manager.AttachAsync(locked, Ct); // reconnect
        Assert.False(_manager.IsWritable(first));
    }

    [Fact]
    public async Task Profiles_without_the_lock_are_writable_and_never_unlocked()
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;

        await _manager.UnlockAsync(id, Ct);

        Assert.True(_manager.IsWritable(id));
        Assert.False(_manager.IsUnlocked(id));
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task A_failed_unlock_leaves_the_workspace_locked()
    {
        await _manager.AttachAsync(_profile with { ReadOnly = true }, Ct);
        var id = _manager.Active!.Id;
        await _manager.GetDataAsync(id, Ct);
        _opened[0].Connection.StopReadOnlySnapshotsAsync(Arg.Any<CancellationToken>()).Throws(new DatabaseException("weg", "ORA-03113"));

        await Assert.ThrowsAsync<DatabaseException>(() => _manager.UnlockAsync(id, Ct));

        Assert.False(_manager.IsWritable(id));
    }

    [Fact]
    public async Task A_session_that_cannot_be_locked_is_closed_and_not_used()
    {
        var locked = _profile with { ReadOnly = true };
        await _manager.AttachAsync(locked, Ct);
        _connector.Opens(_ =>
        {
            var connection = Substitute.For<IDatabaseConnection>();
            connection.UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>()).Throws(new DatabaseException("no", "ORA-01031"));
            _opened.Add(("locked", connection));
            return connection;
        });

        var error = await Assert.ThrowsAsync<DatabaseException>(() => _manager.GetDataAsync(_manager.Active!.Id, Ct));

        Assert.Equal("ORA-01031", error.ErrorCode);
        await _opened.Single().Connection.Received(1).DisposeAsync();
        Assert.Null(_manager.TransactionOf(_manager.Active!.Id));
    }

    /// <summary>WP-86: the active workspace's session opens while the schema is read, not after connecting in front of its first tab.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_session_of_the_workspace_to_be_active_opens_ahead_only_with_tabs_and_attaching_keeps_it(bool withTabs)
    {
        var active = Stored("A", minutesAgo: 1);
        var older = Stored("Older", minutesAgo: 10);
        _store.Saved[older.Id] = older with { Tabs = [Tab("AUFTRAG")] };
        if (withTabs)
        {
            _store.Saved[active.Id] = active with { Tabs = [Tab("KUNDEN")] };
        }

        await _manager.OpenAheadAsync(_profile, Ct);
        if (withTabs)
        {
            await Wait.UntilAsync(() => _opened.Count == 1, "the session opened ahead");
        }
        else
        {
            Assert.Empty(_opened);
        }

        await _manager.AttachAsync(_profile, Ct);
        await _manager.GetDataAsync(active.Id, Ct);

        Assert.Equal(["A"], _opened.Select(o => o.Action)); // one session, opened ahead or on first use – never for "Older"
    }

    /// <summary>Connecting failed (the connection closes) or the manager attaches another profile (Review WP-86, 7).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_session_opened_ahead_closes_when_its_profile_is_not_attached(bool anotherProfile)
    {
        var active = Stored("A");
        _store.Saved[active.Id] = active with { Tabs = [Tab("KUNDEN")] };
        await _manager.OpenAheadAsync(_profile, Ct);
        await Wait.UntilAsync(() => _opened.Count == 1, "the session opened ahead");

        if (anotherProfile)
        {
            var other = TestProfiles.HostPort();
            _secrets.SetPassword(other.Id, "pw");
            await _manager.AttachAsync(other, Ct);
        }
        else
        {
            await _manager.DetachAsync(); // what closing the connection does when connecting failed
        }

        await _opened[0].Connection.Received(1).DisposeAsync();
    }

    [Fact]
    public async Task A_failed_session_open_is_retried_on_next_use()
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(
                _ => Task.FromException<IDatabaseConnection>(new DatabaseException("listener down", "ORA-12541")),
                _ => Task.FromResult(Substitute.For<IDatabaseConnection>()));

        var error = await Assert.ThrowsAsync<DatabaseException>(() => _manager.GetDataAsync(id, Ct));
        await _manager.GetDataAsync(id, Ct);

        Assert.Equal("ORA-12541", error.ErrorCode);
        await _connector.Received(2).OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A workspace session hangs over the VPN like the explorer's (2026-10-28): the open is tried again past its limit.</summary>
    [Fact]
    public async Task A_session_open_past_its_limit_is_tried_again()
    {
        await _manager.AttachAsync(_profile, Ct);
        var session = Substitute.For<IDatabaseConnection>();
        var data = Substitute.For<IDataAccess>();
        session.Data.Returns(data); // not an auto-value: created by whichever thread reads it first
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new TaskCompletionSource<IDatabaseConnection>().Task, Task.FromResult(session));

        var timers = _time.Timers;
        var opening = _manager.GetDataAsync(_manager.Active!.Id, Ct);
        await Wait.UntilAsync(() => _time.Timers > timers);

        _time.Advance(SessionOpening.AttemptLimits[0]);

        Assert.Same(data, await opening.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        await _connector.Received(2).OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Review of the fix (7b): disconnecting while a session opens returns at once; the session opening late is closed.</summary>
    [Fact]
    public async Task Detaching_while_a_session_opens_returns_at_once_and_closes_it_later()
    {
        await _manager.AttachAsync(_profile, Ct);
        var opening = new TaskCompletionSource<IDatabaseConnection>();
        var late = Substitute.For<IDatabaseConnection>();
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(opening.Task);
        var data = _manager.GetDataAsync(_manager.Active!.Id, Ct);
        await Wait.UntilAsync(() => _connector.ReceivedCalls().Any());

        await _manager.DetachAsync().WaitAsync(TimeSpan.FromSeconds(5), Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => data.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        opening.SetResult(late);
        await Wait.UntilAsync(() => late.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IAsyncDisposable.DisposeAsync)));
    }

    [Fact]
    public async Task Missing_password_fails_the_session_open()
    {
        await _manager.AttachAsync(_profile, Ct);
        _secrets.DeletePassword(_profile.Id);

        var error = await Assert.ThrowsAsync<MissingPasswordException>(() => _manager.GetDataAsync(_manager.Active!.Id, Ct));

        Assert.Contains("Passwort", error.Message);
    }

    [Fact]
    public async Task Rename_updates_the_session_action_and_is_saved_after_the_delay()
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        await _manager.GetDataAsync(id, Ct);

        _manager.Rename(id, " Bug 3711 ");

        Assert.Equal("Bug 3711", _manager.Active!.Name);
        await _opened[0].Connection.Received(1).SetActionAsync("Bug 3711", Arg.Any<CancellationToken>());
        Assert.Equal("Workspace 1", _store.Saved[id].Name);
        _time.Advance(WorkspaceManager.SaveDelay);
        Assert.Equal("Bug 3711", _store.Saved[id].Name);
        Assert.Throws<ArgumentException>(() => _manager.Rename(id, ""));
    }

    [Fact]
    public async Task Tab_updates_are_debounced_into_one_save()
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        var saves = _store.SaveCount;

        _manager.UpdateTabs(id, [Tab("KUNDEN")], 0);
        _manager.UpdateTabs(id, [Tab("KUNDEN"), Tab("AUFTRAG")], 1);
        Assert.Equal(saves, _store.SaveCount);

        _time.Advance(WorkspaceManager.SaveDelay);

        Assert.Equal(saves + 1, _store.SaveCount);
        Assert.Equal(["KUNDEN", "AUFTRAG"], _store.Saved[id].Tabs.Select(t => t.Table.Name));
        Assert.Equal(1, _store.Saved[id].ActiveTabIndex);
    }

    [Fact]
    public async Task Unchanged_tabs_are_not_saved_again()
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        _manager.UpdateTabs(id, [Tab("KUNDEN")], 0);
        _time.Advance(WorkspaceManager.SaveDelay);
        var saves = _store.SaveCount;

        _manager.UpdateTabs(id, [Tab("KUNDEN")], 0);
        _time.Advance(WorkspaceManager.SaveDelay);

        Assert.Equal(saves, _store.SaveCount);
    }

    [Fact]
    public async Task Close_saves_disposes_the_session_and_activates_the_neighbor()
    {
        await _manager.AttachAsync(_profile, Ct);
        var first = _manager.Active!;
        var second = await _manager.CreateAsync();
        var third = await _manager.CreateAsync();
        _manager.Activate(second.Id);
        await _manager.GetDataAsync(second.Id, Ct);
        _manager.UpdateTabs(second.Id, [Tab("KUNDEN")], 0);

        await _manager.CloseAsync(second.Id);

        Assert.Equal([first.Id, third.Id], _manager.Open.Select(w => w.Id));
        Assert.Equal(third.Id, _manager.Active!.Id);
        Assert.False(_store.Saved[second.Id].IsOpen);
        Assert.Single(_store.Saved[second.Id].Tabs);
        await _opened[0].Connection.Received(1).DisposeAsync();
        await Assert.ThrowsAsync<WorkspaceClosedException>(() => _manager.GetDataAsync(second.Id, Ct));
    }

    [Fact]
    public async Task Closing_the_last_open_workspace_is_refused()
    {
        await _manager.AttachAsync(_profile, Ct);

        await Assert.ThrowsAsync<RefusedException>(() => _manager.CloseAsync(_manager.Active!.Id));
    }

    [Fact]
    public async Task Reopen_appends_to_the_bar_and_activates()
    {
        await _manager.AttachAsync(_profile, Ct);
        var second = await _manager.CreateAsync();
        await _manager.CloseAsync(_manager.Open[0].Id);
        var closed = Assert.Single(_manager.Closed);

        await _manager.ReopenAsync(closed.Id);

        Assert.Equal([second.Id, closed.Id], _manager.Open.Select(w => w.Id));
        Assert.Equal(closed.Id, _manager.Active!.Id);
        Assert.True(_store.Saved[closed.Id].IsOpen);
    }

    [Fact]
    public async Task Pinned_workspaces_stand_first_a_new_pin_last_among_them_and_an_unpinned_one_right_after_them()
    {
        var a = Stored("A", order: 0);
        var b = Stored("B", order: 1);
        var c = Stored("C", order: 2);
        var d = Stored("D", order: 3);
        await _manager.AttachAsync(_profile, Ct);
        string[] Bar() => [.. _manager.Open.Select(w => w.Name)];

        _manager.SetPinned(c.Id, true);
        Assert.Equal(["C", "A", "B", "D"], Bar());
        _manager.SetPinned(b.Id, true);
        Assert.Equal(["C", "B", "A", "D"], Bar());
        _manager.SetPinned(c.Id, false);
        Assert.Equal(["B", "C", "A", "D"], Bar());

        // A closed pinned workspace stays pinned and comes back in front.
        await _manager.CloseAsync(b.Id);
        Assert.Equal(["C", "A", "D"], Bar());
        await _manager.ReopenAsync(b.Id);
        Assert.Equal(["B", "C", "A", "D"], Bar());

        _time.Advance(WorkspaceManager.SaveDelay);
        Assert.Equal([b.Id], _store.Saved.Values.Where(w => w.IsPinned).Select(w => w.Id));
        Assert.Equal(d.Id, _manager.Open[^1].Id);
        Assert.Equal(a.Id, _manager.Open[2].Id);
    }

    [Fact]
    public async Task Notes_are_cut_to_their_limit_and_saved_after_the_delay_only_when_they_change()
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        var saves = _store.SaveCount;
        var changed = 0;
        _manager.Changed += () => changed++;

        _manager.SetNotes(id, "Bug 3711\n" + new string('x', Workspace.MaxNotesLength));

        Assert.Equal(Workspace.MaxNotesLength, _manager.Active!.Notes.Length);
        Assert.StartsWith("Bug 3711\n", _manager.Active.Notes);
        Assert.Equal(saves, _store.SaveCount);
        Assert.Equal(0, changed); // with every key typed: no re-render of the shell (Review WP-39)
        _time.Advance(WorkspaceManager.SaveDelay);
        Assert.Equal(_manager.Active.Notes, _store.Saved[id].Notes);

        saves = _store.SaveCount;
        _manager.SetNotes(id, _manager.Active.Notes + "more");
        _time.Advance(WorkspaceManager.SaveDelay);
        Assert.Equal(saves, _store.SaveCount);
    }

    [Fact]
    public async Task Only_closed_workspaces_can_be_deleted()
    {
        await _manager.AttachAsync(_profile, Ct);
        var first = _manager.Active!;
        await _manager.CreateAsync();

        await Assert.ThrowsAsync<RefusedException>(() => _manager.DeleteAsync(first.Id));
        await _manager.CloseAsync(first.Id);
        await _manager.DeleteAsync(first.Id);

        Assert.Empty(_manager.Closed);
        Assert.False(_store.Saved.ContainsKey(first.Id));
    }

    [Fact]
    public async Task Detach_flushes_pending_changes_and_closes_all_sessions()
    {
        await _manager.AttachAsync(_profile, Ct);
        var first = _manager.Active!;
        var second = await _manager.CreateAsync();
        await _manager.GetDataAsync(first.Id, Ct);
        await _manager.GetDataAsync(second.Id, Ct);
        _manager.UpdateTabs(first.Id, [Tab("KUNDEN")], 0);

        await _manager.DetachAsync();

        Assert.Single(_store.Saved[first.Id].Tabs);
        await _opened[0].Connection.Received(1).DisposeAsync();
        await _opened[1].Connection.Received(1).DisposeAsync();
        Assert.Empty(_manager.Open);
        Assert.Null(_manager.Active);
        Assert.Null(_manager.Profile);
    }

    [Theory]
    [InlineData("io")]
    [InlineData("json")] // not only IO: any failed save keeps the changes for the next attempt
    public async Task Save_failure_is_reported_and_retried(string kind)
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        _store.FailNextSave = kind == "io" ? new IOException("Datei gesperrt") : new System.Text.Json.JsonException("Datei gesperrt");

        _manager.UpdateTabs(id, [Tab("KUNDEN")], 0);
        await _manager.FlushAsync();

        Assert.Contains("Datei gesperrt", _manager.SaveError);
        Assert.Empty(_store.Saved[id].Tabs);

        await _manager.FlushAsync();

        Assert.Null(_manager.SaveError);
        Assert.Single(_store.Saved[id].Tabs);
    }

    /// <summary>
    /// Review 3.44.0, A21: a failed save waited for the next change or quitting – a crash meanwhile lost the state. It is
    /// tried again by itself.
    /// </summary>
    [Fact]
    public async Task A_failed_save_is_tried_again_without_another_change()
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        _store.FailNextSave = new IOException("Datei gesperrt");

        _manager.UpdateTabs(id, [Tab("KUNDEN")], 0);
        await _manager.FlushAsync();
        Assert.NotNull(_manager.SaveError);

        _time.Advance(TimeSpan.FromSeconds(30));
        await Wait.UntilAsync(() => _manager.SaveError is null, "the save to be tried again"); // the timer's save runs on the pool

        Assert.Single(_store.Saved[id].Tabs);
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS2: the disk was full, the connection dropped, and connecting again put the state of the older
    /// file in the place of the one in memory – and the notice went, too.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_could_not_be_saved_comes_back_from_memory_when_connecting_again(bool savedMeanwhile)
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        _store.FailSaves = new IOException("Datenträger voll");
        _manager.UpdateTabs(id, [Tab("KUNDEN")], 0);

        await _manager.DetachAsync();

        Assert.Equal([id], _manager.Unsaved.Select(w => w.Id));
        Assert.Contains("Datenträger voll", _manager.SaveError);
        if (savedMeanwhile)
        {
            _store.FailSaves = null;
            _time.Advance(WorkspaceSaver.RetryDelay);
            await Wait.UntilAsync(() => _manager.Unsaved.Count == 0, "the save tried again while not connected");
        }

        await _manager.AttachAsync(_profile, Ct);

        Assert.Single(_manager.Active!.Tabs);
        Assert.Equal(savedMeanwhile, _manager.SaveError is null);
        _store.FailSaves = null;
        await _manager.FlushAsync();
        Assert.Empty(_manager.Unsaved);
        Assert.Single(_store.Saved[id].Tabs);
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS5: the workspace that stands in for one whose file cannot be read was saved at once, and was the one
    /// shown from then on.
    /// </summary>
    [Fact]
    public async Task A_workspace_standing_in_for_an_unreadable_one_is_saved_only_once_used()
    {
        _store.LoadErrors.Add("x.json: gesperrt");

        await _manager.AttachAsync(_profile, Ct);
        Assert.NotNull(_manager.Active);
        Assert.Empty(_store.Saved);

        _manager.UpdateTabs(_manager.Active.Id, [Tab("KUNDEN")], 0);
        await _manager.FlushAsync();
        Assert.Single(_store.Saved);
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS6: a save under way held the state of a workspace deleted meanwhile and wrote its file again.
    /// </summary>
    [Fact]
    public async Task A_workspace_deleted_during_a_save_stays_deleted()
    {
        var (a, b) = (Stored("A"), Stored("B", isOpen: false));
        await _manager.AttachAsync(_profile, Ct);
        var (saving, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        _store.OnSave = _ =>
        {
            saving.TrySetResult();
            return go.Task;
        };
        _manager.SetNotes(a.Id, "eins");
        _manager.SetNotes(b.Id, "zwei");
        var flush = _manager.FlushAsync();
        await saving.Task.WaitAsync(Wait.Limit, Ct);

        var deleting = _manager.DeleteAsync(b.Id);
        go.SetResult();
        await Task.WhenAll(flush, deleting).WaitAsync(Wait.Limit, Ct);

        Assert.Equal([a.Id], _store.Saved.Keys);
        Assert.Null(_manager.Find(b.Id));
    }

    /// <summary>GS6: a file that cannot be removed keeps its workspace in the list – it was gone there and back with the next connect.</summary>
    [Fact]
    public async Task A_workspace_whose_file_cannot_be_removed_stays()
    {
        Stored("A");
        var b = Stored("B", isOpen: false);
        await _manager.AttachAsync(_profile, Ct);
        _store.FailDeletes = new IOException("Datei gesperrt");

        await Assert.ThrowsAsync<IOException>(() => _manager.DeleteAsync(b.Id));

        Assert.NotNull(_manager.Find(b.Id));
    }

    /// <summary>GS2: a share behind a silent VPN does not fail, it does not answer; leaving must not wait for its timeout.</summary>
    [Fact]
    public async Task A_save_that_does_not_answer_counts_as_unsaved_until_it_does()
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        var (saving, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        _store.OnSave = _ =>
        {
            saving.TrySetResult();
            return answer.Task;
        };
        _manager.UpdateTabs(id, [Tab("KUNDEN")], 0);

        var waiting = _manager.SaveWithinAsync(TimeSpan.FromSeconds(3));
        await saving.Task.WaitAsync(Wait.Limit, Ct);
        _time.Advance(TimeSpan.FromSeconds(3));
        await waiting.WaitAsync(Wait.Limit, Ct);

        Assert.Equal([id], _manager.Unsaved.Select(w => w.Id));
        Assert.NotNull(_manager.SaveError);
        answer.SetResult();
        await Wait.UntilAsync(() => _manager.Unsaved.Count == 0 && _manager.SaveError is null, "the answer to count");
    }

    /// <summary>
    /// Code review of R28, 1: only what the hanging save held counted as unsaved. A workspace changed since – or while a delete held the
    /// files – was in no question, and gone after "discard".
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_changed_behind_a_save_or_delete_that_does_not_answer_counts_as_unsaved(bool delete)
    {
        await _manager.AttachAsync(_profile, Ct);
        var a = _manager.Active!.Id;
        var b = (await _manager.CreateAsync("B")).Id;
        var closed = (await _manager.CreateAsync("C")).Id;
        await _manager.CloseAsync(closed);
        var (busy, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        Task Hold()
        {
            busy.TrySetResult();
            return answer.Task;
        }

        _store.OnSave = _ => Hold();
        _store.OnDelete = Hold;
        if (!delete)
        {
            _manager.UpdateTabs(a, [Tab("KUNDEN")], 0);
        }

        var hanging = delete ? _manager.DeleteAsync(closed) : _manager.FlushAsync();
        await busy.Task.WaitAsync(Wait.Limit, Ct);
        _manager.UpdateTabs(b, [Tab("AUFTRAG")], 0); // the user works on

        var waiting = _manager.SaveWithinAsync(TimeSpan.FromSeconds(3));
        _time.Advance(TimeSpan.FromSeconds(3));
        await waiting.WaitAsync(Wait.Limit, Ct);

        Assert.Contains(b, _manager.Unsaved.Select(w => w.Id));
        Assert.NotNull(_manager.SaveError);
        _manager.UpdateTabs(a, [Tab("ARTIKEL"), Tab("KUNDEN")], 0); // also what changes while the question is open
        Assert.Contains(a, _manager.Unsaved.Select(w => w.Id));

        answer.SetResult();
        await hanging;
        await _manager.FlushAsync();
        Assert.Empty(_manager.Unsaved);
        Assert.Null(_manager.SaveError);
        Assert.Equal(2, _store.Saved[a].Tabs.Count);
    }

    /// <summary>Code review of R28, 1: a save that had begun before the last change does not make the workspace a saved one.</summary>
    [Fact]
    public async Task A_workspace_changed_during_its_save_stays_unsaved()
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        _store.FailSaves = new IOException("Datenträger voll");
        _manager.UpdateTabs(id, [Tab("KUNDEN")], 0);
        await _manager.FlushAsync();
        _store.FailSaves = null;
        var (saving, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        _store.OnSave = _ =>
        {
            saving.TrySetResult();
            return answer.Task;
        };
        var flush = _manager.FlushAsync();
        await saving.Task.WaitAsync(Wait.Limit, Ct);
        _manager.UpdateTabs(id, [Tab("KUNDEN"), Tab("AUFTRAG")], 0);

        answer.SetResult();
        await flush;

        Assert.Equal([id], _manager.Unsaved.Select(w => w.Id));
        await _manager.FlushAsync();
        Assert.Empty(_manager.Unsaved);
        Assert.Null(_manager.SaveError);
    }

    [Fact]
    public async Task Delete_for_connection_removes_its_stored_workspaces()
    {
        Stored("A");
        Stored("B", isOpen: false);

        await _manager.DeleteForConnectionAsync(_profile.Id);

        Assert.Empty(_store.Saved);
    }

    /// <summary>
    /// Review 3.83.0 windows, A29: a workspace created right before quitting saves from the UI thread, which the app's exit then
    /// blocks: the save waited for that thread, and the exit for the save – five seconds, and no session closed in order.
    /// </summary>
    [Fact]
    public async Task Saving_does_not_wait_for_the_thread_that_waits_for_it()
    {
        var saving = new TaskCompletionSource();
        var held = new TaskCompletionSource();
        var store = new HeldStore(_store, () =>
        {
            saving.TrySetResult();
            return held.Task;
        });
        var manager = new WorkspaceManager(store, new ConnectionManager(Substitute.For<IConnectionStore>(), _secrets), _connector, _time);
        await manager.AttachAsync(_profile, TestContext.Current.CancellationToken);
        store.Holding = true;
        using var ui = new UiThread();

        var ended = await ui.RunAsync(async () =>
        {
            _ = manager.CreateAsync();
            await Task.Run(() => saving.Task);
            _ = Task.Run(held.SetResult);
#pragma warning disable xUnit1031 // the point: the app's exit blocks the UI thread
            return Task.Run(() => manager.FlushAsync()).Wait(TimeSpan.FromSeconds(5));
#pragma warning restore xUnit1031
        });

        Assert.True(ended);
    }

    private sealed class HeldStore(IWorkspaceStore inner, Func<Task> hold) : IWorkspaceStore
    {
        public bool Holding { get; set; }

        public Task<WorkspaceLoadResult> LoadAsync(Guid connectionId, CancellationToken cancellationToken, bool waitForHeld = true) => inner.LoadAsync(connectionId, cancellationToken);

        public async Task SaveAsync(Workspace workspace, CancellationToken cancellationToken)
        {
            if (Holding)
            {
                await hold();
            }

            await inner.SaveAsync(workspace, cancellationToken);
        }

        public Task DeleteAsync(Guid workspaceId, CancellationToken cancellationToken) => inner.DeleteAsync(workspaceId, cancellationToken);

        public Task<IReadOnlyList<string>> DeleteForConnectionAsync(Guid connectionId, CancellationToken cancellationToken) => inner.DeleteForConnectionAsync(connectionId, cancellationToken);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A5: the sessions – and the locks of an open transaction – waited for the workspace files, without a
    /// limit: on a share behind the same silent VPN disconnecting never ended.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sessions_close_beside_a_save_that_does_not_answer(bool workspaceOnly)
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        await _manager.CreateAsync("B");
        await _manager.GetDataAsync(id, Ct);
        var session = Assert.Single(_opened).Connection;
        _store.OnSave = _ => new TaskCompletionSource().Task;
        _manager.UpdateTabs(id, [Tab("KUNDEN")], 0);

        var waits = _time.DueTimes.Count(d => d == WorkspaceManager.SaveWait); // attaching saved, too

        var leaving = workspaceOnly ? _manager.CloseAsync(id) : _manager.DetachAsync();

        await Wait.UntilAsync(() => session.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IAsyncDisposable.DisposeAsync)), "the session to close");
        await Wait.UntilAsync(() => _time.DueTimes.Count(d => d == WorkspaceManager.SaveWait) > waits, "the wait for the file");
        _time.Advance(WorkspaceManager.SaveWait); // once: a second save behind the first waited as long again (code review R37, 7)
        await leaving.WaitAsync(Wait.Limit, Ct);
        Assert.Contains(id, _manager.Unsaved.Select(w => w.Id));
    }

    /// <summary>Code review R37, second pass: a save that was only slow ended while the sessions closed; what the tabs recorded after it was lost.</summary>
    [Fact]
    public async Task Changes_while_the_sessions_close_after_a_slow_save_are_saved()
    {
        await _manager.AttachAsync(_profile, Ct);
        var id = _manager.Active!.Id;
        await _manager.GetDataAsync(id, Ct);
        var closing = new TaskCompletionSource();
        Assert.Single(_opened).Connection.DisposeAsync().Returns(new ValueTask(closing.Task));
        var (saving, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        _store.OnSave = _ =>
        {
            saving.TrySetResult();
            return answer.Task;
        };
        _manager.UpdateTabs(id, [Tab("KUNDEN")], 0);
        var waits = _time.DueTimes.Count(d => d == WorkspaceManager.SaveWait);
        var detaching = _manager.DetachAsync();
        await saving.Task.WaitAsync(Wait.Limit, Ct);
        await Wait.UntilAsync(() => _time.DueTimes.Count(d => d == WorkspaceManager.SaveWait) > waits, "the wait for the file");
        _time.Advance(WorkspaceManager.SaveWait);
        await Wait.UntilAsync(() => _manager.SaveError is not null, "the wait to end");
        answer.SetResult();
        await Wait.UntilAsync(() => _manager.SaveError is null, "the slow save to end");

        _manager.UpdateTabs(id, [Tab("KUNDEN"), Tab("AUFTRAG")], 0);
        closing.SetResult();
        await detaching.WaitAsync(Wait.Limit, Ct);

        Assert.Equal(2, _store.Saved[id].Tabs.Count);
    }
}
