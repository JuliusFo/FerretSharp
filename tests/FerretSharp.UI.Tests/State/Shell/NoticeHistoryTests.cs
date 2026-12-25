using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging.Abstractions;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// The notice history (WP-110): what it keeps, for which connection, and that nothing about Prod keeps a value.
/// </summary>
public sealed class NoticeHistoryTests : IAsyncDisposable
{
    private const string Secret = "Müller";

    private static readonly ConnectionProfile Dev = TestApp.Profile("Dev", ConnectionKind.Dev);
    private static readonly ConnectionProfile Prod = TestApp.Profile("Prod", ConnectionKind.Prod);

    private readonly TestApp _app = new();

    private NoticeHistory Notices => _app.Shell.Work.Notices;

    private static Notice Text(string text, params string[] warnings) => new(text, warnings, DateTimeOffset.UtcNow);

    [Fact]
    public void Only_warnings_and_errors_count_as_unread_until_the_list_was_opened()
    {
        var history = new NoticeHistory();
        history.Add(Text("copied"), NoticeLevel.Info, Dev);
        history.Add(Text("left out"), NoticeLevel.Warning, Dev);
        Assert.Equal((1, false), (history.Unread, history.HasUnreadError));

        history.Add(Text("failed"), NoticeLevel.Error, Dev);
        Assert.Equal((2, true), (history.Unread, history.HasUnreadError));
        Assert.Equal(["failed", "left out", "copied"], history.Entries.Select(e => e.Text));

        var changes = 0;
        history.Changed += () => changes++;
        history.MarkRead();
        history.MarkRead(); // nothing left: no window renders again
        Assert.Equal((0, false, 1), (history.Unread, history.HasUnreadError, changes));
    }

    [Fact]
    public void The_same_notice_in_a_row_is_one_entry_and_unread_again()
    {
        var history = new NoticeHistory();
        history.Add(Text("failed"), NoticeLevel.Error, Dev);
        history.MarkRead();
        history.Add(Text("failed"), NoticeLevel.Error, Dev);

        var entry = Assert.Single(history.Entries);
        Assert.Equal((2, true), (entry.Count, entry.IsUnread));

        history.Add(Text("failed"), NoticeLevel.Error, Prod); // another connection
        history.Add(Text("failed", "why"), NoticeLevel.Error, Prod); // another reason
        history.Add(Text("failed"), NoticeLevel.Error, Dev); // not in a row
        Assert.Equal([1, 1, 1, 2], history.Entries.Select(e => e.Count));
    }

    [Fact]
    public void A_full_list_drops_the_oldest_seen_notice_before_an_unread_error()
    {
        var history = new NoticeHistory();
        history.Add(Text("lost at night"), NoticeLevel.Error, Dev);
        for (var i = 0; i < NoticeHistory.Limit + 5; i++)
        {
            history.Add(Text($"copied {i}"), NoticeLevel.Info, Dev);
        }

        Assert.Equal(NoticeHistory.Limit, history.Entries.Count);
        Assert.Equal("lost at night", history.Entries[^1].Text);
        Assert.Equal("copied 6", history.Entries[^2].Text);

        history.MarkRead();
        history.Add(Text("next"), NoticeLevel.Info, Dev);
        Assert.DoesNotContain(history.Entries, e => e.Text == "lost at night"); // seen: goes like any other
    }

    [Fact]
    public void A_list_full_of_unread_errors_keeps_the_newest()
    {
        var history = new NoticeHistory();
        for (var i = 0; i <= NoticeHistory.Limit; i++)
        {
            history.Add(Text($"failed {i}"), NoticeLevel.Error, Dev);
        }

        history.Add(Text("copied"), NoticeLevel.Info, Dev);

        Assert.Equal(NoticeHistory.Limit, history.Entries.Count);
        Assert.Equal("copied", history.Entries[0].Text);
        Assert.Equal("failed 2", history.Entries[^1].Text);
    }

    [Fact]
    public void On_prod_and_without_a_known_connection_the_values_stay_out()
    {
        var error = new DatabaseException($"value too large for \"{Secret}\"", "ORA-12899");
        foreach (var connection in new[] { Prod, null })
        {
            var history = new NoticeHistory();
            history.Add(Text("not saved", error.Display), NoticeLevel.Error, connection, error);
            history.Add(Text($"{Secret} is no number"), NoticeLevel.Info, connection, masked: "value refused");

            Assert.Equal(["value refused", "not saved"], history.Entries.Select(e => e.Text));
            Assert.Equal(["ORA-12899"], history.Entries[1].Warnings);
        }

        var dev = new NoticeHistory();
        dev.Add(Text("not saved", error.Display), NoticeLevel.Error, Dev, error);
        dev.Add(Text($"{Secret} is no number"), NoticeLevel.Info, Dev, masked: "value refused");
        Assert.Contains(Secret, dev.Entries[0].Text);
        Assert.Contains(Secret, Assert.Single(dev.Entries[1].Warnings));
    }

    [Fact]
    public async Task A_notice_belongs_to_the_shown_connection_unless_it_names_another()
    {
        var dev = await _app.OpenAsync(Dev);
        var prod = await _app.OpenAsync(Prod); // shown

        _app.Shell.Notify("here");
        _app.Shell.Notify("there", on: _app.Shell.SourceOf(dev.Workspaces.Active!.Id));
        _app.Shell.Notify("app", on: NoticeSource.App);
        _app.Shell.Notify("closed", on: _app.Shell.SourceOf(Guid.NewGuid())); // not the shown one: nobody knows whose values

        Assert.Equal([null, null, dev.Id, prod.Id], Notices.Entries.Select(e => e.Connection?.Id));
    }

    [Fact]
    public async Task Every_window_adds_to_the_same_history()
    {
        await _app.OpenAsync(Dev);
        var second = _app.OpenWindow();
        await _app.OpenInAsync(second.Window, Prod);

        _app.Shell.Notify("main");
        second.State.Notify("second");

        Assert.Equal([("second", Prod.Id), ("main", Dev.Id)], Notices.Entries.Select(e => (e.Text, e.Connection!.Id)));
    }

    [Fact]
    public async Task The_error_dialog_is_kept_when_it_opens_by_itself_not_for_details()
    {
        await _app.OpenAsync(Dev);
        var error = new DatabaseException("table or view does not exist", "ORA-00942");

        _app.Shell.ShowError(error, maskValues: false);
        Assert.Empty(Notices.Entries);

        _app.Shell.ShowFailed(error, maskValues: false);
        var entry = Assert.Single(Notices.Entries);
        Assert.Equal((NoticeLevel.Error, error.Display), (entry.Level, Assert.Single(entry.Warnings)));
        Assert.Same(error, _app.Shell.ErrorDetails);
    }

    [Fact]
    public async Task A_refusal_is_no_unread_error_and_a_refused_filter_value_stays_out_on_prod()
    {
        var scope = await _app.OpenAsync(Prod);
        var refused = new QueryValidationException(new Dictionary<int, string> { [0] = $"{Secret} is no number" });
        var result = await _app.Shell.RunDbAsync<int>(NullLogger.Instance, scope.Active, () => throw refused, TestContext.Current.CancellationToken);

        Assert.False(_app.Shell.ShowFailure(result));

        Assert.Contains(Secret, _app.Shell.Notice!.Text); // the toast says it
        Assert.Equal((ShellText.Notices_ValueRefused, NoticeLevel.Info), (Notices.Entries[0].Text, Notices.Entries[0].Level));
        Assert.Equal(0, Notices.Unread);
    }

    [Fact]
    public async Task A_loss_in_the_background_is_one_entry_also_after_the_connection_moved()
    {
        var dev = await _app.OpenAsync(Dev);
        await _app.OpenAsync(Prod);

        Assert.True(dev.Active.ReportLost(TestApp.LostError()));
        _app.Pump();

        var entry = Assert.Single(Notices.Entries);
        Assert.Equal((ConnectionViewText.Connection_Lost, NoticeLevel.Error, (Guid?)Dev.Id), (entry.Text, entry.Level, entry.Connection?.Id));

        var second = _app.OpenWindow();
        _app.Hub.Move(dev, second.Window);
        _app.Pump();
        second.State.ReportConnectionFailure(dev.Id, dev.Lost); // its new window reports it anew
        Assert.Single(Notices.Entries);
    }

    [Fact]
    public async Task Each_failed_attempt_by_hand_is_noted()
    {
        _app.Secrets.SetPassword(Dev.Id, "pw");
        _app.FailOpen = () => new DatabaseException("no listener", "ORA-12541");
        var scope = _app.Window.Show(Dev);
        await scope.Active.ConnectAsync(Dev, CancellationToken.None);
        _app.Pump();
        await scope.Active.ConnectAsync(Dev, CancellationToken.None);
        _app.Pump();

        var entry = Assert.Single(Notices.Entries); // the same twice in a row
        Assert.Equal((ShellText.Status_ConnectionFailed, 2, (Guid?)Dev.Id), (entry.Text, entry.Count, entry.Connection?.Id));
    }

    [Fact]
    public async Task Reconnecting_by_itself_notes_the_loss_and_how_it_ended()
    {
        await _app.Settings.UpdateAsync(s => s with { AutoReconnect = true }, TestContext.Current.CancellationToken);
        var scope = await _app.OpenAsync(Dev);
        _app.FailOpen = () => new DatabaseException("no listener", "ORA-12541");

        Assert.True(scope.Active.ReportLost(TestApp.LostError()));
        for (var minute = 0; minute < 15; minute++)
        {
            await Wait.UntilAsync(() => Settled(scope), "the attempt ended");
            _app.Time.Advance(TimeSpan.FromMinutes(1));
        }

        await Wait.UntilAsync(() => Settled(scope) && _app.Controller.Reconnect.RunOf(scope) is null, "it gave up");
        Assert.Equal([TextFormat.Format(ShellText.AutoReconnect_GaveUp, "Dev"), ConnectionViewText.Connection_Lost], Notices.Entries.Select(e => e.Text));
        Assert.Equal(2, Notices.Unread);
    }

    /// <summary>Review M3: a logon trigger writes what it likes; the attempt's error is no DatabaseException, so its text stayed.</summary>
    [Fact]
    public async Task A_refused_login_on_prod_keeps_only_the_code()
    {
        _app.Secrets.SetPassword(Prod.Id, "pw");
        _app.FailOpen = () => new DatabaseException($"account of {Secret} is locked", "ORA-20001");
        var scope = _app.Window.Show(Prod);
        await scope.Active.ConnectAsync(Prod, CancellationToken.None);
        _app.Pump();

        Assert.Equal(["ORA-20001"], Assert.Single(Notices.Entries).Warnings);
    }

    [Fact]
    public async Task Giving_up_reconnecting_on_prod_keeps_only_the_code()
    {
        await _app.Settings.UpdateAsync(s => s with { AutoReconnect = true }, TestContext.Current.CancellationToken);
        var scope = await _app.OpenAsync(Prod);
        _app.FailOpen = () => new DatabaseException($"account of {Secret} is locked", "ORA-20001"); // not worth a retry

        Assert.True(scope.Active.ReportLost(TestApp.LostError()));
        await Wait.UntilAsync(() => Settled(scope) && _app.Controller.Reconnect.RunOf(scope) is null, "it gave up");

        Assert.Equal(TextFormat.Format(ShellText.AutoReconnect_GaveUp, "Prod"), Notices.Entries[0].Text);
        Assert.Equal(["ORA-20001"], Notices.Entries[0].Warnings);
        Assert.Contains(Secret, Assert.Single(_app.Shell.Notice!.Warnings)); // the toast says it
    }

    /// <summary>Review M4: the loss and the action that ran into it were two unread errors with the same ORA-03113.</summary>
    [Fact]
    public async Task A_loss_during_an_action_is_one_entry_the_dialog_still_opens()
    {
        var scope = await _app.OpenAsync(Dev);
        var lost = TestApp.LostError();
        var result = await _app.Shell.RunDbAsync<int>(NullLogger.Instance, scope.Active, () => throw lost, TestContext.Current.CancellationToken);

        Assert.False(_app.Shell.ShowFailure(result));
        _app.Shell.Notify("names off", level: NoticeLevel.Warning, on: new(scope.Id), error: TestApp.LostError()); // a read in the background
        _app.Pump();

        Assert.Equal([ConnectionViewText.Connection_Lost], Notices.Entries.Select(e => e.Text));
        Assert.Same(lost, _app.Shell.ErrorDetails);
        Assert.Equal("names off", _app.Shell.Notice!.Text);
    }

    /// <summary>Second pass of the review: the loss came while the model was matched again; what the reload left was gone with it.</summary>
    [Fact]
    public async Task A_notice_that_says_more_than_the_loss_is_kept()
    {
        var scope = await _app.OpenAsync(Dev);
        var lost = TestApp.LostError();
        Assert.True(scope.Active.ReportLost(lost));
        _app.Pump();

        _app.Shell.Notify("reloaded", [$"model: {lost.Display}"], level: NoticeLevel.Warning, on: new(scope.Id), error: lost);
        Assert.Single(Notices.Entries);

        _app.Shell.Notify("reloaded", ["KUNDEN keeps its structure", $"model: {lost.Display}"], level: NoticeLevel.Warning, on: new(scope.Id), error: lost);
        Assert.Equal(["reloaded", ConnectionViewText.Connection_Lost], Notices.Entries.Select(e => e.Text));
    }

    [Fact]
    public async Task A_lost_session_of_a_connection_that_is_not_lost_is_kept()
    {
        var scope = await _app.OpenAsync(Dev);

        _app.Shell.ShowFailed(TestApp.LostError(), maskValues: false, new(scope.Id)); // nobody reported it: no other line

        Assert.Equal([ShellText.ErrorDialog_Title], Notices.Entries.Select(e => e.Text));
    }

    /// <summary>Review K1: a copy stopped by ORA-00001 and an export that stopped in the background left the bell silent.</summary>
    [Fact]
    public async Task A_refusal_around_a_database_error_is_an_error_one_in_the_background_a_warning()
    {
        var scope = await _app.OpenAsync(Dev);
        async Task<DbResult<int>> Refused(Exception? cause) => await _app.Shell.RunDbAsync<int>(
            NullLogger.Instance, scope.Active, () => throw new RefusedException("stopped", cause), TestContext.Current.CancellationToken);

        _app.Shell.ShowFailure(await Refused(null));
        _app.Shell.ShowFailure(await Refused(null), inBackground: true);
        _app.Shell.ShowFailure(await Refused(new DatabaseException("unique constraint", "ORA-00001")));

        Assert.Equal([NoticeLevel.Error, NoticeLevel.Warning, NoticeLevel.Info], Notices.Entries.Select(e => e.Level));
    }

    private bool Settled(ConnectionScope scope)
    {
        _app.Pump();
        return _app.Controller.Reconnect.RunOf(scope) is not { Phase: not ReconnectPhase.Waiting };
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>Deep review 3.84.0 write path, A18: rows of Prod copied into Dev – the notice of Dev kept Oracle's text with their values.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failed_copy_of_masked_rows_leaves_no_value_in_the_notices_of_its_target(bool mask)
    {
        var scope = await _app.OpenAsync(Dev);
        var failure = new RefusedException("ORA-00001: unique constraint violated on (EMAIL: 'a@b.de')", new DatabaseException("unique constraint violated on (EMAIL: 'a@b.de')", "ORA-00001"));

        var result = await _app.Shell.CallDbAsync<bool>(_app.Log, scope.Active, () => throw failure, mask);
        Assert.False(_app.Shell.ShowFailure(result));

        var kept = Notices.Entries.First();
        Assert.Contains("ORA-00001", kept.Text);
        Assert.Equal(!mask, kept.Text.Contains("a@b.de", StringComparison.Ordinal));
        Assert.Contains("a@b.de", _app.Shell.Notice!.Text); // the notice itself says everything
    }
}
