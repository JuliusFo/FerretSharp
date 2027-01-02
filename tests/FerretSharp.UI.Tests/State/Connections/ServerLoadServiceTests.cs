using FerretSharp.Core.Connections;
using FerretSharp.Core.ServerLoad;
using FerretSharp.Testing;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FerretSharp.UI.Tests.State;

/// <summary>WP-75: the server load page looks at the server on a session of its own, every interval, only while it is shown.</summary>
public sealed class ServerLoadServiceTests : IAsyncDisposable
{
    private static readonly DateTime T0 = new(2026, 11, 7, 10, 0, 0);

    private readonly InMemorySecretStore _secrets = new();
    private readonly CountingTimeProvider _time = new();
    private readonly IServerLoadReader _reader = Substitute.For<IServerLoadReader>();
    private readonly IDatabaseConnection _connection = FakeDatabase.Connection();
    private readonly IDatabaseConnector _connector;
    private readonly ConnectionManager _connections;
    private readonly ServerLoadService _service;
    private readonly ConnectionProfile _profile = Profile("Prod");
    private DateTime _serverTime = T0;

    public ServerLoadServiceTests()
    {
        _secrets.SetPassword(_profile.Id, "secret");
        _connection.ServerLoad.Returns(_reader);
        _connector = FakeDatabase.Connector(_ => _connection);
        _reader.ReadEnvironmentAsync(Arg.Any<CancellationToken>()).Returns(new ServerEnvironment(0, 1, 4));
        _reader.ReadCountersAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _serverTime = _serverTime.AddSeconds(30);
            return new LoadCounters(_serverTime, T0, 4, 0, 0, 0, 0, 0, 0, 0, new Dictionary<string, long>());
        });
        _reader.ReadStatementsAsync(Arg.Any<DateTime?>(), Arg.Any<CancellationToken>()).Returns([]);
        _reader.ReadActiveSessionsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _connections = new ConnectionManager(Substitute.For<IConnectionStore>(), _secrets);
        _service = new ServerLoadService(_connections, _connector,
            NullLogger<ServerLoadService>.Instance, _time);
    }

    public ValueTask DisposeAsync() => _service.DisposeAsync();

    private static ConnectionProfile Profile(string name) =>
        new(Guid.NewGuid(), name, ConnectionKind.Prod, new HostPortAddress("db", 1521, "ERP", null), "app", null, false);

    private int Looks => _reader.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IServerLoadReader.ReadCountersAsync));

    /// <summary>The loop waits for its next look (the interval's timer is set).</summary>
    private Task ParkedAsync(int times = 1) =>
        Wait.UntilAsync(() => _time.DueTimes.Count(d => d == ServerLoadService.Interval) >= times, "the loop to wait for the next look");

    [Fact]
    public async Task The_shown_page_looks_on_its_own_session_every_interval_unless_paused_and_leaving_it_closes_the_session()
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();

        var view = _service.For(_profile.Id);
        Assert.Equal(ServerLoadStatus.Watching, view.Status);
        Assert.Equal(4, view.Environment!.Cpus);
        await _connector.Received(1).OpenAsync(_profile, "secret", ServerLoadService.SessionAction, Arg.Any<CancellationToken>());
        Assert.Equal(1, Looks);

        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(2);
        Assert.Equal(2, Looks);
        Assert.NotNull(view.Tracker.Latest);

        await _service.RefreshAsync(_profile); // looks at once; its wish to look must not outlive this round (E2E)
        await ParkedAsync(3);
        Assert.Equal(3, Looks);
        _service.SetPaused(_profile.Id, true);
        var lastLook = view.LastLookAt;
        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(4);
        Assert.Equal(3, Looks);
        Assert.Equal(lastLook, view.LastLookAt); // review of WP-75: paused, "As of" stays at the latest real look

        await _service.RefreshAsync(_profile); // while paused: one look
        await ParkedAsync(5);
        Assert.Equal(4, Looks);
        Assert.NotEqual(lastLook, view.LastLookAt);

        await _service.HideAsync(_profile.Id);

        await _connection.Received(1).DisposeAsync();
        Assert.Equal(ServerLoadStatus.Idle, view.Status);
        Assert.NotNull(view.Tracker.LastLookAt); // what was seen stays for the next visit
    }

    /// <summary>
    /// Deep review 3.84.0 long-run, LB5: minimized the page went on looking, all night. It rests while every window that shows it is minimized, and
    /// looks at once when one comes back.
    /// </summary>
    [Fact]
    public async Task Minimized_it_does_not_look_until_the_window_is_back()
    {
        var (one, two) = (new object(), new object());
        await _service.ShowAsync(_profile, one);
        await ParkedAsync();
        await _service.ShowAsync(_profile, two); // the same connection in a second window
        await _service.SetMinimizedAsync(_profile.Id, one, true);
        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(2);
        Assert.Equal(2, Looks); // the other window still shows it

        await _service.SetMinimizedAsync(_profile.Id, two, true);
        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(3);
        Assert.Equal(2, Looks);

        await _service.SetMinimizedAsync(_profile.Id, two, false);
        await ParkedAsync(4);
        Assert.Equal(3, Looks);

        await _service.SetMinimizedAsync(_profile.Id, two, true);
        await _service.HideAsync(_profile.Id, two); // the minimized one closes, the other is minimized still
        Assert.True(_service.For(_profile.Id).Unseen);
        await _service.HideAsync(_profile.Id, one);
        Assert.False(_service.For(_profile.Id).Unseen); // shown again it looks

        // The word that the window was minimized comes after the page left (code review of R35, 1): it is no page any more.
        await _service.SetMinimizedAsync(_profile.Id, one, true);
        await _service.ShowAsync(_profile, new object());
        Assert.False(_service.For(_profile.Id).Unseen);
    }

    /// <summary>Code review of R35, 5: at rest for a while, the session goes, and the first look after it opens a new one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // paused, the page stays as it is until asked (second code review of R35)
    public async Task Minimized_for_long_it_closes_its_session(bool paused)
    {
        var page = new object();
        await _service.ShowAsync(_profile, page);
        await ParkedAsync();
        if (paused)
        {
            _service.SetPaused(_profile.Id, true); // "false" would wake the loop to a look
        }

        await _service.SetMinimizedAsync(_profile.Id, page, true);

        await Wait.UntilAsync(() =>
        {
            _time.Advance(ServerLoadService.Interval);
            return _connection.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IAsyncDisposable.DisposeAsync));
        }, "the session closed");
        Assert.Equal(1, Looks);

        var rounds = _time.DueTimes.Count(d => d == ServerLoadService.Interval);
        await _service.SetMinimizedAsync(_profile.Id, page, false);
        if (paused)
        {
            await ParkedAsync(rounds + 1);
            _time.Advance(ServerLoadService.Interval);
            await ParkedAsync(rounds + 2);
            Assert.Equal(1, Looks);
            _service.SetPaused(_profile.Id, false);
        }

        // Restored while the loop still closes the session, it looks in that round and once more for the wake: never exactly two.
        await Wait.UntilAsync(() => Looks >= 2, "a look on a new session");
    }

    [Fact]
    public async Task Without_rights_the_page_says_what_is_missing_and_tries_again_only_on_refresh()
    {
        _reader.ReadEnvironmentAsync(Arg.Any<CancellationToken>())
            .Returns<ServerEnvironment>(_ => throw new ServerLoadUnavailableException("GRANT SELECT_CATALOG_ROLE TO <user>"), _ => new ServerEnvironment(0, 1, 4));

        await _service.ShowAsync(_profile);
        var view = _service.For(_profile.Id);
        await Wait.UntilAsync(() => view.Status == ServerLoadStatus.Unavailable, "the refusal");

        Assert.Equal("GRANT SELECT_CATALOG_ROLE TO APP", view.Error);
        await _connection.Received(1).DisposeAsync();
        Assert.DoesNotContain(ServerLoadService.Interval, _time.DueTimes);

        await _service.RefreshAsync(_profile);
        await ParkedAsync();

        Assert.Equal(ServerLoadStatus.Watching, view.Status);
        Assert.Null(view.Error);
    }

    [Fact]
    public async Task A_failed_look_closes_the_session_and_the_next_one_opens_a_new_session()
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        var view = _service.For(_profile.Id);
        _reader.ReadActiveSessionsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<ActiveSession>>(new DatabaseException("ORA-03113: end-of-file on communication channel", "ORA-03113")), Task.FromResult<IReadOnlyList<ActiveSession>>([]));

        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(2);

        Assert.Equal(ServerLoadStatus.Failed, view.Status);
        Assert.Contains("ORA-03113", view.Error, StringComparison.Ordinal);
        await _connection.Received(1).DisposeAsync();

        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(3);

        Assert.Equal(ServerLoadStatus.Watching, view.Status);
        await _connector.Received(2).OpenAsync(_profile, "secret", ServerLoadService.SessionAction, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Pages_of_two_connections_both_look_and_leaving_one_stops_only_its_own()
    {
        var other = Profile("Test");
        _secrets.SetPassword(other.Id, "secret");
        await _service.ShowAsync(_profile);
        await ParkedAsync();

        await _service.ShowAsync(other); // in a second window, or a new page built before the old one goes
        await ParkedAsync(2);
        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(4);
        Assert.Equal(4, Looks);
        Assert.Equal([ServerLoadStatus.Watching, ServerLoadStatus.Watching], new[] { _profile, other }.Select(p => _service.For(p.Id).Status));

        await _service.HideAsync(_profile.Id);
        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(5);

        Assert.Equal(ServerLoadStatus.Idle, _service.For(_profile.Id).Status);
        Assert.Equal(ServerLoadStatus.Watching, _service.For(other.Id).Status);
        Assert.Equal(5, Looks);
    }

    [Fact]
    public async Task A_page_built_anew_for_the_same_connection_goes_on_when_the_old_one_goes()
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();

        await _service.ShowAsync(_profile);
        await _service.HideAsync(_profile.Id);

        Assert.Equal(ServerLoadStatus.Watching, _service.For(_profile.Id).Status);
        await _service.HideAsync(_profile.Id);
        Assert.Equal(ServerLoadStatus.Idle, _service.For(_profile.Id).Status);
    }

    [Fact]
    public async Task A_refused_login_is_not_tried_again_by_itself()
    {
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IDatabaseConnection>(new DatabaseException("ORA-01017: invalid credential or not authorized", "ORA-01017")));

        await _service.ShowAsync(_profile);
        var view = _service.For(_profile.Id);
        await Wait.UntilAsync(() => view.Stopped, "the refusal");

        // Review of WP-75: every 30 s a new login would lock the account after FAILED_LOGIN_ATTEMPTS – the loop does not wait
        // for a next look at all (without the fix it set its timer).
        Assert.DoesNotContain(ServerLoadService.Interval, _time.DueTimes);
        await _connector.Received(1).OpenAsync(_profile, "secret", ServerLoadService.SessionAction, Arg.Any<CancellationToken>());
        Assert.Equal(ServerLoadStatus.Failed, view.Status);
        Assert.Contains("ORA-01017", view.Error, StringComparison.Ordinal);

        Assert.Equal(ServerLoadText.ServerLoad_StoppedRefused, view.StoppedHint); // not "Refresh tries again" (code review R13, 3)

        await _service.HideAsync(_profile.Id);
        await _service.ShowAsync(_profile); // review 3.83.0, C3: leaving the page and coming back is no new attempt either
        await _service.RefreshAsync(_profile);
        await Wait.UntilAsync(() => view.Stopped, "refused without a login"); // decision of the user, 2026-12-22
        Assert.Null(view.StoppedHint); // the refusal remembered names the way out itself
        await _connector.Received(1).OpenAsync(_profile, "secret", ServerLoadService.SessionAction, Arg.Any<CancellationToken>());

        _connections.AllowLogin(_profile, "secret"); // the user connected again
        await _service.RefreshAsync(_profile);
        await Wait.UntilAsync(() => _connector.ReceivedCalls().Count() == 2, "the second attempt");
    }

    /// <summary>
    /// Review 3.70.0, A5: a password typed for this run and refused is forgotten, as by the other sessions – the server load
    /// sent it again with every "Refresh", and a few clicks locked the account (FAILED_LOGIN_ATTEMPTS).
    /// </summary>
    [Fact]
    public async Task A_password_entered_for_this_run_and_refused_is_asked_for_again_instead_of_sent_on_refresh()
    {
        var typed = Profile("Typed");
        var connections = new ConnectionManager(Substitute.For<IConnectionStore>(), _secrets);
        connections.SetPassword(typed.Id, "wrong", remember: false);
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IDatabaseConnection>(new DatabaseException("ORA-01017: invalid credential or not authorized", "ORA-01017")));
        await using var service = new ServerLoadService(connections, _connector, NullLogger<ServerLoadService>.Instance, _time);

        await service.ShowAsync(typed);
        var view = service.For(typed.Id);
        await Wait.UntilAsync(() => view.Stopped, "the refusal");
        await service.RefreshAsync(typed);
        await Wait.UntilAsync(() => view.Error?.Contains("kein Passwort", StringComparison.Ordinal) == true, "the question for the password");

        await _connector.Received(1).OpenAsync(typed, "wrong", ServerLoadService.SessionAction, Arg.Any<CancellationToken>());
        Assert.Contains("„Typed“", view.Error, StringComparison.Ordinal);
    }

    /// <summary>
    /// "Refresh" right as the loop gave up, before it had returned: it was taken for a running one, and nothing looked any more (the
    /// test above failed once in many runs, deep review 3.83.0 table design, DT17).
    /// </summary>
    [Fact]
    public async Task Refresh_while_the_stopped_loop_still_returns_starts_a_new_one()
    {
        _reader.ReadEnvironmentAsync(Arg.Any<CancellationToken>())
            .Returns(_ => throw new ServerLoadUnavailableException("no rights"), _ => new ServerEnvironment(0, 1, 4));
        var view = _service.For(_profile.Id);
        using var release = new ManualResetEventSlim();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _service.Changed += () =>
        {
            if (view.Stopped && held.TrySetResult())
            {
                release.Wait(Wait.Limit, TestContext.Current.CancellationToken); // the loop is still here
            }
        };
        await _service.ShowAsync(_profile);
        await held.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);

        var refresh = _service.RefreshAsync(_profile);
        release.Set();
        await refresh.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);

        await Wait.UntilAsync(() => view.Status == ServerLoadStatus.Watching, "the new loop to look");
        Assert.Equal(2, _reader.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IServerLoadReader.ReadEnvironmentAsync)));
    }

    /// <summary>The page left while "Refresh" waits for the old loop: a new one would look at the server for nobody.</summary>
    [Fact]
    public async Task Refresh_of_a_page_left_meanwhile_starts_nothing()
    {
        _reader.ReadEnvironmentAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new ServerLoadUnavailableException("no rights"));
        await _service.ShowAsync(_profile);
        var view = _service.For(_profile.Id);
        await Wait.UntilAsync(() => view.Stopped, "the loop to give up");

        await _service.HideAsync(_profile.Id);
        await _service.RefreshAsync(_profile);

        Assert.True(view.Stopped);
        await _connector.Received(1).OpenAsync(_profile, "secret", ServerLoadService.SessionAction, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Review 3.70.0, C5: the list since loading had no test at all – it needs the page's session, reads with the view's
    /// sort and filter, and a read past its limit says so instead of spinning.
    /// </summary>
    [Fact]
    public async Task The_list_since_loading_reads_on_the_page_s_session_and_gives_up_past_its_limit()
    {
        await _service.LoadSinceLoadAsync(_profile);
        var view = _service.For(_profile.Id);
        Assert.Equal(ServerLoadText.ServerLoad_NotWatching, view.SinceLoadError);

        await _service.ShowAsync(_profile);
        await ParkedAsync();
        var rows = new List<StatementRow>();
        _reader.ReadTopSinceLoadAsync(Arg.Any<TopStatementSort>(), Arg.Any<StatementFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(rows);
        await _service.LoadSinceLoadAsync(_profile);
        Assert.Same(rows, view.SinceLoad);
        Assert.Null(view.SinceLoadError);
        Assert.Equal(_time.GetUtcNow(), view.SinceLoadAt);

        _reader.ReadTopSinceLoadAsync(Arg.Any<TopStatementSort>(), Arg.Any<StatementFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>()); // a silent line; ends with the limit
                return (IReadOnlyList<StatementRow>)[];
            });
        var loading = _service.LoadSinceLoadAsync(_profile);
        await Wait.UntilAsync(() => _time.DueTimes.Contains(ServerLoadService.LookupTimeout), "the limit of the read");
        _time.Advance(ServerLoadService.LookupTimeout);
        await loading.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);

        Assert.Equal(ServerLoadText.ServerLoad_TimedOut, view.SinceLoadError);
        Assert.False(view.SinceLoadLoading);
    }

    /// <summary>
    /// Review 3.84.0 app statements, AS8: the page shown again in this mode kept the list of hours ago under a new "As of".
    /// </summary>
    [Fact]
    public async Task The_list_since_loading_is_read_again_when_the_page_is_shown_again()
    {
        IReadOnlyList<StatementRow> old = [new StatementRow("old", 1, default, null, null)], fresh = [new StatementRow("new", 1, default, null, null)];
        _reader.ReadTopSinceLoadAsync(Arg.Any<TopStatementSort>(), Arg.Any<StatementFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(old, fresh);
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        var view = _service.For(_profile.Id);
        view.Mode = ServerLoadMode.SinceLoad;
        await _service.LoadSinceLoadAsync(_profile);
        Assert.Same(old, view.SinceLoad);

        await _service.HideAsync(_profile.Id);
        _time.Advance(TimeSpan.FromHours(3));
        await _service.ShowAsync(_profile);

        await Wait.UntilAsync(() => ReferenceEquals(fresh, view.SinceLoad), "the list to be read again");
        Assert.Equal(_time.GetUtcNow(), view.SinceLoadAt);
        await Wait.UntilAsync(() => // later looks leave it alone: reading it costs the server
        {
            _time.Advance(ServerLoadService.Interval);
            return Looks >= 4;
        }, "two more looks");
        await _reader.Received(2).ReadTopSinceLoadAsync(Arg.Any<TopStatementSort>(), Arg.Any<StatementFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A line gone silent: the call ends only when the session is closed (<c>SessionGate</c>), not on its token.</summary>
    private Func<Task<IReadOnlyList<StatementRow>>> SilentUntilClosed()
    {
        var closed = new TaskCompletionSource<IReadOnlyList<StatementRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _connection.When(c => c.DisposeAsync()).Do(_ => closed.TrySetCanceled());
        return () => closed.Task;
    }

    /// <summary>Code review of R27, 2: the loop waited for the list without a limit, over a silent VPN for ever.</summary>
    [Fact]
    public async Task A_silent_line_under_the_list_read_with_the_page_ends_with_the_limit_of_a_look()
    {
        var silent = SilentUntilClosed();
        _reader.ReadTopSinceLoadAsync(default, StatementFilter.None, default, TestContext.Current.CancellationToken).ReturnsForAnyArgs(_ => silent());
        var view = _service.For(_profile.Id);
        view.Mode = ServerLoadMode.SinceLoad;
        await _service.ShowAsync(_profile);
        await Wait.UntilAsync(() => view.SinceLoadLoading, "the list to be read");

        await Wait.UntilAsync(() => _time.DueTimes.Count(d => d == ServerLoadService.LookTimeout) >= 1, "the limit of reading the list");
        _time.Advance(ServerLoadService.LookTimeout);

        await Wait.UntilAsync(() => view.Status == ServerLoadStatus.Failed, "the end of the wait");
        await _connection.Received().DisposeAsync();
        Assert.Equal((false, ServerLoadText.ServerLoad_TimedOut), (view.SinceLoadLoading, view.SinceLoadError));
        // The list's limit, not the ten minutes of the baseline read in the same round (second pass, K3).
        Assert.Equal(FerretSharp.Core.Resources.TextFormat.Format(ServerLoadText.ServerLoad_LookTimedOut, 120), view.Error);
        await Wait.UntilAsync(() =>
        {
            _time.Advance(ServerLoadService.Interval);
            return Looks >= 2;
        }, "the next look");
    }

    /// <summary>Code review of R27, 5: a click on a column while the page connects took the wish to read the list again with it.</summary>
    [Fact]
    public async Task A_list_asked_for_while_the_page_connects_is_read_once_there_is_a_session()
    {
        IReadOnlyList<StatementRow> old = [new StatementRow("old", 1, default, null, null)], fresh = [new StatementRow("new", 1, default, null, null)];
        _reader.ReadTopSinceLoadAsync(default, StatementFilter.None, default, TestContext.Current.CancellationToken).ReturnsForAnyArgs(old, fresh);
        var view = _service.For(_profile.Id);
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        view.Mode = ServerLoadMode.SinceLoad;
        await _service.LoadSinceLoadAsync(_profile);
        await _service.HideAsync(_profile.Id);
        var open = new TaskCompletionSource<IDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        _connector.OpenAsync(_profile, "secret", "", TestContext.Current.CancellationToken).ReturnsForAnyArgs(_ => open.Task);
        await _service.ShowAsync(_profile);
        await Wait.UntilAsync(() => view.Status == ServerLoadStatus.Connecting, "connecting");

        view.Sort = TopStatementSort.Rows;
        await _service.LoadSinceLoadAsync(_profile);
        Assert.Null(view.SinceLoadError); // it comes by itself: nothing to click
        open.SetResult(_connection);

        await Wait.UntilAsync(() => ReferenceEquals(fresh, view.SinceLoad), "the list in the new order");
        await _reader.Received(1).ReadTopSinceLoadAsync(TopStatementSort.Rows, Arg.Any<StatementFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Code review of R27, 6: the lines of the old order stayed under the new column without a word.</summary>
    [Fact]
    public async Task A_read_ended_with_its_session_leaves_no_list_of_another_order_and_is_read_again()
    {
        var silent = SilentUntilClosed();
        IReadOnlyList<StatementRow> byCpu = [new StatementRow("by-cpu", 1, default, null, null)], byRows = [new StatementRow("by-rows", 1, default, null, null)];
        _reader.ReadTopSinceLoadAsync(default, StatementFilter.None, default, TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(_ => Task.FromResult(byCpu), _ => silent(), _ => Task.FromResult(byRows));
        var view = _service.For(_profile.Id);
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        view.Mode = ServerLoadMode.SinceLoad;
        await _service.LoadSinceLoadAsync(_profile);
        _reader.ReadCountersAsync(Arg.Any<CancellationToken>()).Returns(
            _ => throw new DatabaseException("ORA-03113", "ORA-03113"),
            _ => new LoadCounters(T0.AddHours(1), T0, 4, 0, 0, 0, 0, 0, 0, 0, new Dictionary<string, long>()));

        view.Sort = TopStatementSort.Rows;
        var list = _service.LoadSinceLoadAsync(_profile);
        await Wait.UntilAsync(() => view.SinceLoadLoading, "the second read");
        _service.SetPaused(_profile.Id, false); // wakes the loop: its look fails and closes the session
        await list.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);

        Assert.Empty(view.SinceLoad);
        Assert.Equal(ServerLoadText.ServerLoad_NotWatching, view.SinceLoadError);
        await Wait.UntilAsync(() =>
        {
            _time.Advance(ServerLoadService.Interval);
            return ReferenceEquals(byRows, view.SinceLoad);
        }, "the list of the next session");
        Assert.Null(view.SinceLoadError);
    }

    [Fact]
    public async Task A_new_sort_cancels_the_read_before_whose_end_leaves_the_new_one_alone()
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        var view = _service.For(_profile.Id);
        var first = new TaskCompletionSource<IReadOnlyList<StatementRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<IReadOnlyList<StatementRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = CancellationToken.None;
        _reader.ReadTopSinceLoadAsync(TopStatementSort.Cpu, Arg.Any<StatementFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            token = call.Arg<CancellationToken>();
            return first.Task;
        });
        _reader.ReadTopSinceLoadAsync(TopStatementSort.Rows, Arg.Any<StatementFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(second.Task);
        var byCpu = _service.LoadSinceLoadAsync(_profile);
        await Wait.UntilAsync(() => token.CanBeCanceled, "the first read");
        view.Sort = TopStatementSort.Rows;
        var byRows = _service.LoadSinceLoadAsync(_profile);

        Assert.True(token.IsCancellationRequested);
        first.SetResult([new StatementRow("by-cpu", 1, default, null, null)]);
        await byCpu;
        Assert.True(view.SinceLoadLoading);
        Assert.Empty(view.SinceLoad);

        IReadOnlyList<StatementRow> rows = [new StatementRow("by-rows", 1, default, null, null)];
        second.SetResult(rows);
        await byRows;
        Assert.Same(rows, view.SinceLoad);
        Assert.False(view.SinceLoadLoading);
    }

    [Fact]
    public async Task A_look_hanging_on_a_silent_line_gives_up_closes_the_session_and_the_next_look_opens_a_new_one()
    {
        var hang = new TaskCompletionSource<LoadCounters>();
        _connection.DisposeAsync().Returns(_ =>
        {
            hang.TrySetCanceled(); // closing the session ends a call hanging on it (OracleSession.DisposeAsync)
            return ValueTask.CompletedTask;
        });
        // Every opening waits for the test until its limit is seen: the fakes answer at once, and an opening that has ended
        // before WithinLimitAsync waits for it sets no timer (Task.WaitAsync of a finished task) – CI red on main.
        var opening = OpeningHeld();
        await _service.ShowAsync(_profile);
        await Wait.UntilAsync(() => _time.DueTimes.Count(d => d == ServerLoadService.BaselineTimeout) == 1, "the baseline's limit");
        opening.SetResult(new ServerEnvironment(0, 1, 4));
        await ParkedAsync();
        var view = _service.For(_profile.Id);
        _reader.ReadCountersAsync(Arg.Any<CancellationToken>()).Returns(
            hang.Task, Task.FromResult(new LoadCounters(T0.AddHours(1), T0, 4, 0, 0, 0, 0, 0, 0, 0, new Dictionary<string, long>())));

        _time.Advance(ServerLoadService.Interval);
        await Wait.UntilAsync(() => _time.DueTimes.Count(d => d == ServerLoadService.LookTimeout) >= 1, "the look's limit (opening has the baseline's)");
        _time.Advance(ServerLoadService.LookTimeout);
        await ParkedAsync(2);

        Assert.Equal(ServerLoadStatus.Failed, view.Status);
        Assert.Contains("120", view.Error, StringComparison.Ordinal);
        await _connection.Received().DisposeAsync();

        opening = OpeningHeld();
        _time.Advance(ServerLoadService.Interval);
        // Third review of WP-75: only the first opening read the baseline – the reopening has the short limit.
        await Wait.UntilAsync(() => _time.DueTimes.Count(d => d == ServerLoadService.LookTimeout) == 2, "the reopening's limit");
        opening.SetResult(new ServerEnvironment(0, 1, 4));
        await ParkedAsync(3);
        Assert.Equal(ServerLoadStatus.Watching, view.Status);
        await _connector.Received(2).OpenAsync(_profile, "secret", ServerLoadService.SessionAction, Arg.Any<CancellationToken>());
        Assert.Equal(1, _time.DueTimes.Count(d => d == ServerLoadService.BaselineTimeout));
    }

    /// <summary>The next opening hangs on reading the environment until the result is set; like the session, it ends when cancelled.</summary>
    private TaskCompletionSource<ServerEnvironment> OpeningHeld()
    {
        var opening = new TaskCompletionSource<ServerEnvironment>(TaskCreationOptions.RunContinuationsAsynchronously);
        _reader.ReadEnvironmentAsync(Arg.Any<CancellationToken>()).Returns(call => opening.Task.WaitAsync(call.Arg<CancellationToken>()));
        return opening;
    }

    [Fact]
    public async Task The_details_of_a_statement_whose_cursor_is_gone_still_bring_its_whole_text()
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        _connection.Schema.GetCursorByIdAsync("abc", Arg.Any<CancellationToken>()).Returns((Core.Query.CursorInfo?)null);
        _reader.ReadFullTextAsync("abc", Arg.Any<CancellationToken>()).Returns(new StatementText("SELECT the whole text FROM dual", false));
        _reader.ReadFullTextAsync("cut", Arg.Any<CancellationToken>()).Returns(new StatementText(new string('ä', 511), true));

        await _service.SelectAsync(_profile, "abc");

        var view = _service.For(_profile.Id);
        Assert.Equal("SELECT the whole text FROM dual", view.FullText);
        Assert.False(view.CursorLoading);
        Assert.NotNull(view.CursorError); // not in the shared pool: no figures, no plan

        // What V$SQLSTATS keeps of a cursor gone from V$SQL may be cut at 1000 bytes: never taken as the whole text, shown as cut.
        await _service.SelectAsync(_profile, "cut");
        Assert.Null(view.FullText);
        Assert.Equal(new string('ä', 511), view.KeptText);
    }

    [Fact]
    public async Task A_lookup_ended_by_closing_the_session_clears_its_spinner()
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        _connection.Schema.GetCursorByIdAsync("abc", Arg.Any<CancellationToken>())
            .Returns(Task.FromException<Core.Query.CursorInfo?>(new OperationCanceledException()));

        await _service.SelectAsync(_profile, "abc");

        var view = _service.For(_profile.Id);
        Assert.False(view.CursorLoading); // review of WP-75: it turned until the statement was clicked twice
        Assert.Null(view.CursorError);
    }

    /// <summary>
    /// Review of the statement dialog: each step through it queued a lookup at the session's gate, and all were waited for;
    /// the same statement chosen again had its spinner cleared by the end of the first lookup.
    /// </summary>
    [Fact]
    public async Task A_new_choice_cancels_the_lookup_before_and_its_end_leaves_the_new_one_alone()
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        var firstStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<Core.Query.CursorInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _connection.Schema.GetCursorByIdAsync("abc", Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (Interlocked.Increment(ref calls) > 1)
            {
                return await second.Task;
            }

            var token = call.Arg<CancellationToken>();
            firstStarted.SetResult(token);
            await Task.Delay(Timeout.Infinite, token); // a lookup hanging at the gate until cancelled
            return null;
        });
        _reader.ReadFullTextAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((StatementText?)null);

        var first = _service.SelectAsync(_profile, "abc");
        var firstToken = await firstStarted.Task;
        var again = _service.SelectAsync(_profile, "abc");
        await first.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken); // without the cancel it ends only with the lookup's 30 s limit

        var view = _service.For(_profile.Id);
        Assert.True(firstToken.IsCancellationRequested);
        Assert.True(view.CursorLoading); // still the second lookup's spinner
        Assert.Null(view.CursorError);

        second.SetResult(null);
        await again;
        Assert.False(view.CursorLoading);
        Assert.NotNull(view.CursorError); // not in the pool: the second one's result
    }

    [Fact]
    public async Task Leaving_the_page_forgets_the_statement_shown_so_the_dialog_does_not_open_by_itself()
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        _connection.Schema.GetCursorByIdAsync("abc", Arg.Any<CancellationToken>()).Returns((Core.Query.CursorInfo?)null);
        await _service.SelectAsync(_profile, "abc");

        await _service.HideAsync(_profile.Id);

        Assert.Null(_service.For(_profile.Id).Selected);
    }

    [Fact]
    public async Task A_refresh_during_a_look_and_pausing_right_after_look_no_more()
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        var gate = new TaskCompletionSource<LoadCounters>(TaskCreationOptions.RunContinuationsAsynchronously);
        _reader.ReadCountersAsync(Arg.Any<CancellationToken>()).Returns(gate.Task);

        _time.Advance(ServerLoadService.Interval);
        await Wait.UntilAsync(() => Looks == 2, "the second look");
        await _service.RefreshAsync(_profile); // falls into the running look (second review of WP-75)
        _service.SetPaused(_profile.Id, true);
        gate.SetResult(new LoadCounters(T0.AddHours(1), T0, 4, 0, 0, 0, 0, 0, 0, 0, new Dictionary<string, long>()));
        await ParkedAsync(3); // the refresh woke the wait after the look; the round after it is paused
        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(4);

        Assert.Equal(2, Looks);
    }

    [Fact]
    public async Task Reading_all_cursors_gets_a_longer_limit_and_twice_past_it_the_page_stops()
    {
        var hang = new TaskCompletionSource<IReadOnlyList<StatementCounters>>();
        _connection.DisposeAsync().Returns(_ =>
        {
            hang.TrySetCanceled(); // closing the session ends the read
            hang = new TaskCompletionSource<IReadOnlyList<StatementCounters>>();
            return ValueTask.CompletedTask;
        });
        // Like the session: a cancelled call ends at once.
        _reader.ReadStatementsAsync(null, Arg.Any<CancellationToken>()).Returns(call => hang.Task.WaitAsync(call.Arg<CancellationToken>()));

        await _service.ShowAsync(_profile);
        var view = _service.For(_profile.Id);
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            // Reading the baseline, not still opening: moving the clock earlier would run out SessionOpening's own limits.
            await Wait.UntilAsync(() => view.Status == ServerLoadStatus.Baseline
                                        && _time.DueTimes.Count(d => d == ServerLoadService.BaselineTimeout) >= attempt, "the baseline being read");
            _time.Advance(ServerLoadService.LookTimeout);
            Assert.NotEqual(ServerLoadStatus.Failed, view.Status); // two minutes are not the baseline's limit
            _time.Advance(ServerLoadService.BaselineTimeout - ServerLoadService.LookTimeout);
            if (attempt == 1)
            {
                await ParkedAsync();
                _time.Advance(ServerLoadService.Interval);
            }
        }

        await Wait.UntilAsync(() => view.Stopped, "the stop");
        Assert.Contains("10", view.Error, StringComparison.Ordinal);
        await _connector.Received(2).OpenAsync(_profile, "secret", ServerLoadService.SessionAction, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void The_statement_dialog_steps_through_the_list_as_shown_and_not_from_a_statement_outside_it()
    {
        List<StatementRow> rows = [.. new[] { "a", "b", "c" }.Select(id => new StatementRow(id, 1, default, null, null))];

        Assert.Equal((null, "b"), ServerLoadView.Neighbours(rows, "a"));
        Assert.Equal(("a", "c"), ServerLoadView.Neighbours(rows, "b"));
        Assert.Equal(("b", null), ServerLoadView.Neighbours(rows, "c"));
        Assert.Equal((null, null), ServerLoadView.Neighbours(rows, "from-a-session"));
    }

    /// <summary>
    /// Review 3.83.0, A3: the page left while its session opened. The open was never cancelled, read the whole baseline
    /// afterwards, and nobody closed the session – not even at the end of the app.
    /// </summary>
    [Fact]
    public async Task A_page_left_while_its_session_opens_cancels_the_open_and_leaves_none()
    {
        var opening = new TaskCompletionSource<IDatabaseConnection>();
        var token = CancellationToken.None;
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            token = call.Arg<CancellationToken>();
            return opening.Task;
        });
        await _service.ShowAsync(_profile);
        await Wait.UntilAsync(() => token.CanBeCanceled, "opening");

        await _service.HideAsync(_profile.Id).WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);

        Assert.True(token.IsCancellationRequested);
        opening.SetResult(_connection); // opened although cancelled
        await Wait.UntilAsync(() => _connection.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IAsyncDisposable.DisposeAsync)), "the late session to close");
        Assert.Empty(_reader.ReceivedCalls());
        Assert.Null(_service.For(_profile.Id).Connection);
    }

    /// <summary>
    /// Review 3.84.0 app statements, AS7: an error nobody expected ended the loop, the page went on saying "every 30 s", and leaving
    /// it threw the same error.
    /// </summary>
    [Fact]
    public async Task A_look_that_fails_unexpectedly_stops_with_a_word_and_refresh_starts_again()
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        var view = _service.For(_profile.Id);
        _reader.ReadStatementsAsync(Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<IReadOnlyList<StatementCounters>>(new OverflowException("too large")), _ => Task.FromResult<IReadOnlyList<StatementCounters>>([]));

        _time.Advance(ServerLoadService.Interval);

        await Wait.UntilAsync(() => view.Stopped, "the stop");
        Assert.Equal((ServerLoadStatus.Failed, "too large", ServerLoadText.ServerLoad_StoppedRetry), (view.Status, view.Error, view.StoppedHint));
        await _connection.Received(1).DisposeAsync();
        await _service.RefreshAsync(_profile);
        await Wait.UntilAsync(() => view.Status == ServerLoadStatus.Watching, "the new loop to look");
        await _service.HideAsync(_profile.Id);
    }

    /// <summary>Review 3.83.0, A16: a cancel that is not the page's own (a DBA) ended the loop without a word; now it shows, and the next look goes on.</summary>
    [Fact]
    public async Task A_look_cancelled_by_the_database_shows_and_the_next_one_goes_on()
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        var view = _service.For(_profile.Id);
        var cancelled = false;
        _reader.ReadStatementsAsync(Arg.Any<DateTime?>(), Arg.Any<CancellationToken>()).Returns(_ => cancelled
            ? Task.FromResult<IReadOnlyList<StatementCounters>>([])
            : Task.FromException<IReadOnlyList<StatementCounters>>(new OperationCanceledException("ORA-01013")));

        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(2);

        Assert.Equal((ServerLoadStatus.Failed, ServerLoadText.ServerLoad_LookCancelled), (view.Status, view.Error));
        cancelled = true;
        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(3);
        Assert.Equal(ServerLoadStatus.Watching, view.Status);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C8.</summary>
    [Fact]
    public async Task The_last_visible_page_gone_the_minimized_one_rests()
    {
        var (one, two) = (new object(), new object());
        await _service.ShowAsync(_profile, one);
        await _service.ShowAsync(_profile, two);
        await _service.SetMinimizedAsync(_profile.Id, one, true);
        await _service.HideAsync(_profile.Id, two);
        Assert.True(_service.For(_profile.Id).Unseen);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C8: otherwise it logs in with every look.</summary>
    [Fact]
    public async Task Restored_it_keeps_its_session()
    {
        var page = new object();
        await _service.ShowAsync(_profile, page);
        await ParkedAsync();
        await _service.SetMinimizedAsync(_profile.Id, page, true);
        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(2);
        await _service.SetMinimizedAsync(_profile.Id, page, false);
        await ParkedAsync(3);
        for (var i = 4; i < 4 + ServerLoadService.CloseUnseenAfter / ServerLoadService.Interval + 2; i++)
        {
            _time.Advance(ServerLoadService.Interval);
            await ParkedAsync(i);
        }

        await _connector.Received(1).OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A12: paused in sight, nobody pinged its session; a firewall dropped it, and the first look after
    /// hours hung for minutes. One that does not answer is closed quietly.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Paused_it_pings_its_session_and_closes_one_that_does_not_answer(bool gone)
    {
        await _service.ShowAsync(_profile);
        await ParkedAsync();
        _service.SetPaused(_profile.Id, true);
        _connection.PingIfIdleAsync(default, TestContext.Current.CancellationToken).ReturnsForAnyArgs(
            _ => gone ? Task.FromException<bool>(new DatabaseException("gone", "ORA-03113")) : Task.FromResult(true));

        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(2);
        _time.Advance(ServerLoadService.Interval);
        await ParkedAsync(3);

        var view = _service.For(_profile.Id);
        Assert.Equal((1, ServerLoadStatus.Watching, null), (Looks, view.Status, view.Error));
        Assert.Equal(gone ? 1 : 2, _connection.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IDatabaseConnection.PingIfIdleAsync)));
        Assert.Equal(gone, view.Connection is null);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A13: the page of a second window goes on the UI thread as the app ends, and the exit blocks that
    /// thread waiting for the service – which waited for the page's turn until the limit of the exit.
    /// </summary>
    [Fact]
    public async Task Ending_on_the_ui_thread_does_not_wait_for_a_page_that_leaves_there()
    {
        using var ui = new UiThread();
        var service = new ServerLoadService(_connections, _connector, NullLogger<ServerLoadService>.Instance, _time);
        await service.ShowAsync(_profile);
        await ParkedAsync();
        _connection.DisposeAsync().Returns(_ => new ValueTask(Task.Delay(50))); // the page's way goes on after an await

        var ended = await ui.RunAsync(() =>
        {
            _ = service.HideAsync(_profile.Id);
            return Task.FromResult(Task.Run(() => service.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3)));
        }).WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);

        Assert.True(ended);
    }
}
