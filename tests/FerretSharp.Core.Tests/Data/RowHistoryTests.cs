using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
using NSubstitute;

namespace FerretSharp.Core.Tests.Data;

/// <summary>The history of a row (WP-124): each version against the one before, and how far back it is read.</summary>
public sealed class RowHistoryTests
{
    private static readonly TableDetails Orders = new(
        new TableSummary("APP", "ORDERS", TableKind.Table),
        [new("ID", "NUMBER", null, false, null, null, false, false, null, 1), new("STATUS", "VARCHAR2", null, false, null, null, true, false, null, 2)], ["ID"], [], false);

    private static readonly RowKey.PrimaryKey Key = new([1m]);
    private static readonly DateTimeOffset ServerNow = new(2020, 1, 1, 12, 0, 0, TimeSpan.FromHours(5)); // far from the clock of the PC
    private readonly IDataAccess _data = Substitute.For<IDataAccess>();
    private readonly List<TimeSpan> _asked = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RowVersion Version(RowVersionKind kind, long? scn, string status) => new(kind, scn, null, new RowData(Key, [1m, status]));

    [Fact]
    public void The_newest_version_comes_first_and_each_names_what_changed_against_the_one_before()
    {
        // Oracle promises no order (it returned the newest first in every measurement).
        var entries = RowHistory.Compare(new([
            Version(RowVersionKind.Existing, null, "open"), Version(RowVersionKind.Changed, 30, "done"), Version(RowVersionKind.Changed, 60, "again"),
            Version(RowVersionKind.Deleted, 40, "done"), Version(RowVersionKind.Changed, 20, "done"), Version(RowVersionKind.Inserted, 50, "new")], false));

        Assert.Equal([60L, 50L, 40L, 30L, 20L, null], entries.Select(e => e.Version.Scn));
        Assert.Equal([1], entries[0].Changed);
        Assert.Null(entries[1].Before); // inserted by a later transaction: another row that took the key
        Assert.Null(entries[2].Before);
        Assert.True(entries[3].NothingChanged); // an update that wrote the same values
        Assert.Equal("open", entries[4].Before!.Values[1]);
        Assert.False(entries[5].NothingChanged);
    }

    /// <summary>Deleted and inserted again in one transaction (also a row moved to another partition): both of one SCN, the insert is the later one.</summary>
    [Fact]
    public void A_row_replaced_within_a_transaction_is_compared_with_what_it_replaced()
    {
        var entries = RowHistory.Compare(new([
            Version(RowVersionKind.Deleted, 20, "open"), Version(RowVersionKind.Inserted, 20, "moved"), Version(RowVersionKind.Existing, null, "open")], false));

        Assert.Equal([RowVersionKind.Inserted, RowVersionKind.Deleted, RowVersionKind.Existing], entries.Select(e => e.Kind));
        Assert.Equal([1], entries[0].Changed);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)] // cut: the version before was only not read
    public async Task An_update_without_a_version_before_it_means_another_key_until_then(bool more, bool expected)
    {
        Answer(_ => new([Version(RowVersionKind.Changed, 20, "a")], more));

        var history = await ReadAsync();
        Assert.Equal(expected, history.TookTheKey(history.Entries[^1]));
    }

    /// <summary>Review of WP-124, 6: a row took the key of a deleted one – in the middle, "changed" stood there without a marked cell.</summary>
    [Fact]
    public async Task A_row_that_took_the_key_of_a_deleted_one_is_told()
    {
        Answer(_ => new([Version(RowVersionKind.Changed, 30, "other"), Version(RowVersionKind.Deleted, 20, "a"), Version(RowVersionKind.Existing, null, "a")], true));

        var history = await ReadAsync();

        Assert.Equal([true, false, false], history.Entries.Select(history.TookTheKey));
    }

    /// <summary>With the right on V$UNDOSTAT the undo's reach is asked for first, without it the periods are halved – both end where Oracle answers.</summary>
    [Theory]
    [InlineData(null, new[] { 1440, 720, 360, 180, 90 }, RowHistoryStart.Undo)]
    [InlineData(120, new[] { 120, 90 }, RowHistoryStart.Undo)]
    [InlineData(100, new[] { 100 }, RowHistoryStart.Undo)]
    public async Task The_period_gets_shorter_until_the_undo_reaches_and_says_so(int? reach, int[] asked, RowHistoryStart start)
    {
        _data.UndoReachAsync(Ct).Returns(reach is { } minutes ? TimeSpan.FromMinutes(minutes) : null);
        Answer(back => back > TimeSpan.FromMinutes(100) ? throw new DatabaseException("too old", back > TimeSpan.FromHours(3) ? "ORA-30052" : "ORA-01555") : None);

        var history = await ReadAsync();

        Assert.Equal(asked, _asked.Select(a => (int)a.TotalMinutes));
        Assert.Equal((start, ServerNow - _asked[^1]), (history.Start, history.From));
        Assert.False(history.HasChanges);
    }

    [Fact]
    public async Task A_day_back_is_all_that_is_asked_for_without_knowing_the_undo()
    {
        Answer(_ => None);

        Assert.Equal(RowHistoryStart.Asked, (await ReadAsync()).Start);
        Assert.Equal([RowHistory.Longest], _asked);
    }

    [Fact]
    public async Task After_ddl_the_history_starts_just_behind_it()
    {
        _data.UndoReachAsync(Ct).Returns(TimeSpan.FromDays(3));
        _data.SinceDdlAsync(Orders.Table.Ref, Ct).Returns(TimeSpan.FromHours(5));
        Answer(back => back >= TimeSpan.FromHours(5) ? throw new DatabaseException("changed", "ORA-01466") : None);

        var history = await ReadAsync();

        Assert.Equal([TimeSpan.FromDays(3), TimeSpan.FromHours(5) - RowHistory.AfterDdl], _asked); // the undo's reach first where it is the longer one
        Assert.Equal(RowHistoryStart.Ddl, history.Start);
    }

    /// <summary>
    /// Review of WP-124, 5: across a change of the clock the time since the DDL is an hour off, and the start behind it is refused again –
    /// shorter periods still find the history.
    /// </summary>
    [Theory]
    [InlineData(180)] // an hour too long
    [InlineData(-10)] // an hour too short: nothing to go by
    [InlineData(null)]
    public async Task A_wrong_time_of_the_ddl_ends_in_a_shorter_period(int? told)
    {
        _data.SinceDdlAsync(Orders.Table.Ref, Ct).Returns(told is { } minutes ? TimeSpan.FromMinutes(minutes) : null);
        Answer(back => back >= TimeSpan.FromMinutes(120) ? throw new DatabaseException("changed", "ORA-01466") : None);

        var history = await ReadAsync();

        Assert.Equal((TimeSpan.FromMinutes(90), RowHistoryStart.Ddl), (_asked[^1], history.Start));
        await _data.Received(1).SinceDdlAsync(Orders.Table.Ref, Ct);
    }

    [Theory]
    [InlineData("ORA-01466", 3)] // the DDL ran a moment ago
    [InlineData("ORA-01555", null)]
    [InlineData("ORA-41900", null)]
    [InlineData("ORA-30051", null)] // a temporary table
    public async Task What_no_period_can_read_is_reported_and_explained(string code, int? sinceDdl)
    {
        _data.SinceDdlAsync(Orders.Table.Ref, Ct).Returns(sinceDdl is { } seconds ? TimeSpan.FromSeconds(seconds) : null);
        Answer(_ => throw new DatabaseException("no", code));

        var error = await Assert.ThrowsAsync<DatabaseException>(ReadAsync);

        Assert.Equal(code, error.ErrorCode);
        Assert.NotNull(DataDiffErrors.ExplainHistory(error, Orders.Table.Ref));
    }

    private static readonly RowVersionsRead None = new([Version(RowVersionKind.Existing, null, "open")], false);

    private Task<RowHistory> ReadAsync() => RowHistory.ReadAsync(_data, Orders, Key, Ct);

    /// <summary>The database answers by how far back it is asked; the SCN carries that in seconds.</summary>
    private void Answer(Func<TimeSpan, RowVersionsRead> versions)
    {
        _data.PointBackAsync(default, Ct).ReturnsForAnyArgs(call =>
        {
            _asked.Add(call.Arg<TimeSpan>());
            return new DatabasePoint((long)call.Arg<TimeSpan>().TotalSeconds, "DB") { At = ServerNow - call.Arg<TimeSpan>() };
        });
        _data.ReadRowVersionsAsync(Orders, Key, 0, Ct).ReturnsForAnyArgs(call => versions(TimeSpan.FromSeconds(call.Arg<long>())));
    }
}
