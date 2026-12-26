using FerretSharp.Core.ServerLoad;

namespace FerretSharp.Core.Tests.ServerLoad;

public sealed class ServerLoadTrackerTests
{
    private static readonly DateTime T0 = new(2026, 11, 7, 10, 0, 0);
    private static readonly DateTime Startup = new(2026, 11, 1, 6, 0, 0);

    internal static LoadCounters Counters(
        DateTime at, long dbTime = 0, long dbCpu = 0, long busy = 0, long idle = 0, long executions = 0,
        IReadOnlyDictionary<string, long>? waits = null, DateTime? startedAt = null) =>
        new(at, startedAt ?? Startup, 4, busy, idle, dbTime, dbCpu, executions, executions * 10, executions / 10, waits ?? new Dictionary<string, long>());

    internal static StatementCounters Cursor(string sqlId, long executions, long cpu, long plan = 1, long gets = 0, int con = 0) =>
        new(sqlId, plan, con, new StatementFigures(executions, cpu, cpu * 2, gets, 0, executions, executions, 0, 0, 0));

    /// <summary>A tracker with a baseline at <see cref="T0"/>.</summary>
    private static ServerLoadTracker Started(params StatementCounters[] cursors)
    {
        var tracker = new ServerLoadTracker();
        tracker.AddLoad(Counters(T0));
        tracker.Rebase(Counters(T0), cursors);
        return tracker;
    }

    /// <summary>The next look, <paramref name="seconds"/> after the latest one, with the cursors active since.</summary>
    private static void Look(ServerLoadTracker tracker, double seconds, params StatementCounters[] changed)
    {
        tracker.AddLoad(Counters(tracker.LastLookAt!.Value.AddSeconds(seconds)));
        tracker.AddStatements(changed);
    }

    [Fact]
    public void The_load_between_two_looks_is_an_average_per_second()
    {
        var tracker = new ServerLoadTracker();
        Assert.Null(tracker.AddLoad(Counters(T0, dbTime: 1_000_000, dbCpu: 500_000, busy: 100, idle: 300, executions: 1000,
            waits: new Dictionary<string, long> { ["User I/O"] = 0 })));

        // 30 s: 90 s DB time → 3 active sessions, 30 s DB CPU → 1 on CPU; busy 300 cs of 1200 → 25 %.
        var sample = tracker.AddLoad(Counters(T0.AddSeconds(30), dbTime: 91_000_000, dbCpu: 30_500_000, busy: 400, idle: 1200, executions: 7000,
            waits: new Dictionary<string, long> { ["User I/O"] = 45_000_000, ["Concurrency"] = 3_000_000 }))!;

        Assert.Equal(3, sample.ActiveSessions, 6);
        Assert.Equal(1, sample.CpuSessions, 6);
        Assert.Equal(1.0 / 3, sample.DbCpuShare!.Value, 6);
        Assert.Equal(0.25, sample.HostCpu!.Value, 6);
        Assert.Equal(200, sample.ExecutionsPerSecond, 6);
        Assert.Equal(1.5, sample.WaitingSessions["User I/O"], 6);
        Assert.Equal(0.1, sample.WaitingSessions["Concurrency"], 6); // a class new in this look counts from 0
        Assert.Equal("User I/O", sample.TopWaitClass!.Value.Key);
        Assert.False(sample.AfterGap);
        Assert.Equal([sample], tracker.History);
    }

    [Theory]
    [InlineData(false, 5_000)] // counters smaller than before: the instance began again
    [InlineData(true, 2_000_000)] // another startup time
    public void After_a_restart_of_the_instance_there_is_no_sample_and_the_cursors_need_a_new_baseline(bool otherStartup, long dbTime)
    {
        var tracker = Started();
        tracker.AddLoad(Counters(T0.AddSeconds(30), dbTime: 1_000_000, executions: 100));

        var sample = tracker.AddLoad(Counters(T0.AddSeconds(60), dbTime: dbTime, executions: 5000,
            startedAt: otherStartup ? Startup.AddDays(6) : null));

        Assert.Null(sample);
        Assert.True(tracker.NeedsBaseline);
    }

    [Fact]
    public void A_cursor_counts_what_it_did_since_the_look_before_and_a_cursor_loaded_meanwhile_from_zero()
    {
        var tracker = Started(Cursor("old", executions: 100, cpu: 1000), Cursor("reloaded", executions: 50, cpu: 900), Cursor("idle", 7, 70));

        Look(tracker, 30,
            Cursor("old", executions: 110, cpu: 1600), // +10, +600
            Cursor("reloaded", executions: 3, cpu: 30), // smaller than held: loaded again, counts from 0
            Cursor("new", executions: 1, cpu: 5_000_000), // not in the baseline: loaded after it – one expensive run
            Cursor("idle", 7, 70)); // read again without change

        var top = tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 10);

        Assert.Equal(["new", "old", "reloaded"], top.Select(r => r.SqlId));
        Assert.Equal((10, 600), (top[1].Figures.Executions, top[1].Figures.CpuTime));
        Assert.Equal((3, 30), (top[2].Figures.Executions, top[2].Figures.CpuTime));
        Assert.Equal(T0.AddSeconds(30), top[0].LastActive);
    }

    [Fact]
    public void The_plans_of_a_statement_add_up_and_are_counted()
    {
        var tracker = Started(Cursor("a", 10, 100, plan: 1), Cursor("a", 10, 100, plan: 2));

        Look(tracker, 30, Cursor("a", 15, 150, plan: 1), Cursor("a", 12, 120, plan: 2));

        var row = Assert.Single(tracker.Top(null, TopStatementSort.Executions, StatementFilter.None, 10));
        Assert.Equal((7, 70, 2), (row.Figures.Executions, row.Figures.CpuTime, row.Plans));
    }

    [Fact]
    public void A_statement_whose_one_row_names_another_plan_counts_only_what_it_did_since()
    {
        // V$SQLSTATS keeps one row per SQL_ID; a bind-aware statement switches its PLAN_HASH_VALUE between child cursors while
        // the figures run on (E2E after WP-75: twice its whole figures within 15 minutes).
        var tracker = Started(Cursor("bind_aware", 2_000_000, 60_000_000, plan: 1));

        Look(tracker, 30, Cursor("bind_aware", 2_000_100, 60_003_000, plan: 2));
        Look(tracker, 30, Cursor("bind_aware", 2_000_150, 60_004_500, plan: 3));
        Look(tracker, 30, Cursor("bind_aware", 2_000_160, 60_004_800, plan: 1));

        var row = Assert.Single(tracker.Top(TimeSpan.FromMinutes(5), TopStatementSort.Executions, StatementFilter.None, 10));
        Assert.Equal((160, 4800, 3), (row.Figures.Executions, row.Figures.CpuTime, row.Plans));
        Assert.Equal(160, tracker.Top(null, TopStatementSort.Executions, StatementFilter.None, 10)[0].Figures.Executions);
    }

    [Fact]
    public void The_same_statement_in_two_containers_counts_per_container_and_adds_up_in_the_list()
    {
        // In the root of a container database V$SQLSTATS shows the same SQL_ID once per pluggable database.
        var tracker = Started(Cursor("shared", 1000, 10_000, con: 3), Cursor("shared", 500, 5000, con: 4));

        Look(tracker, 30,
            Cursor("shared", 2, 20, con: 3), // smaller than held: loaded again in this container, counts from 0
            Cursor("shared", 510, 5100, con: 4)); // +10, +100

        var row = Assert.Single(tracker.Top(null, TopStatementSort.Executions, StatementFilter.None, 10));
        Assert.Equal((12, 120), (row.Figures.Executions, row.Figures.CpuTime));
    }

    [Fact]
    public void A_window_counts_only_the_looks_lying_in_it_completely()
    {
        var tracker = Started(Cursor("early", 0, 0), Cursor("late", 0, 0));
        Look(tracker, 30, Cursor("early", 1, 900));
        Look(tracker, 600, Cursor("late", 1, 100)); // after a gap of 10 min: spans more than the 5-min window
        Look(tracker, 30, Cursor("late", 2, 200));

        Assert.Equal([("late", 100L)], tracker.Top(TimeSpan.FromMinutes(5), TopStatementSort.Cpu, StatementFilter.None, 10).Select(r => (r.SqlId, r.Figures.CpuTime)));
        Assert.Equal([("late", 200L)], tracker.Top(TimeSpan.FromSeconds(640), TopStatementSort.Cpu, StatementFilter.None, 10).Select(r => (r.SqlId, r.Figures.CpuTime)));
        Assert.Equal([("early", 900L), ("late", 200L)], tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 10).Select(r => (r.SqlId, r.Figures.CpuTime)));
        Assert.True(tracker.History[1].AfterGap);
    }

    /// <summary>
    /// Review 3.84.0 app statements, AS14: daylight saving time ends, the server's clock goes back an hour. "Last 5 min" counted
    /// the looks from before, which then lay in its future.
    /// </summary>
    [Fact]
    public void After_the_clock_went_back_a_window_does_not_count_the_looks_before()
    {
        var tracker = Started(Cursor("before", 0, 0), Cursor("after", 0, 0));
        Look(tracker, 3000, Cursor("before", 1, 900));
        Look(tracker, 30, Cursor("before", 2, 1800));

        Look(tracker, 30 - 3600);
        Assert.Null(tracker.Latest);
        Look(tracker, 30, Cursor("after", 1, 100));
        Look(tracker, 600, Cursor("after", 2, 200));

        Assert.Equal(["after"], tracker.Top(TimeSpan.FromHours(1), TopStatementSort.Cpu, StatementFilter.None, 10).Select(r => r.SqlId));
        Assert.Equal(["before", "after"], tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 10).Select(r => r.SqlId)); // since opened stays
        Assert.All(tracker.History, s => Assert.True(s.To <= tracker.LastLookAt));
    }

    /// <summary>
    /// Code review of R27, 8: the clock went back while the page was closed, or the instance restarted then. By local time the gap of
    /// 70 minutes had taken 10, so "last 15 min" counted its work; by UTC it is what it was.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_gap_over_the_end_of_daylight_saving_time_is_as_long_as_it_was(bool restarted)
    {
        var summer = TimeSpan.FromHours(2);
        LoadCounters At(double minutes, TimeSpan offset, DateTime? startedAt = null) =>
            Counters(T0.AddMinutes(minutes) + offset, startedAt: startedAt, executions: restarted && startedAt is null ? 1000 : 2000) with { Utc = T0.AddMinutes(minutes) };
        var tracker = new ServerLoadTracker();
        tracker.AddLoad(At(0, summer));
        tracker.Rebase(At(0, summer), [Cursor("before", 0, 0), Cursor("gap", 0, 0), Cursor("after", 0, 0)]);
        tracker.AddLoad(At(0.5, summer));
        tracker.AddStatements([Cursor("before", 1, 100)]);

        var winter = summer - TimeSpan.FromHours(1);
        var again = At(70.5, winter, restarted ? T0.AddMinutes(30) : null);
        tracker.AddLoad(again);
        Assert.Equal(restarted, tracker.NeedsBaseline);
        if (restarted)
        {
            tracker.Rebase(again, [Cursor("after", 0, 0)]);
        }
        else
        {
            Assert.Equal(70 * 60, (tracker.Latest!.To - tracker.Latest.From).TotalSeconds);
            Assert.Equal(T0.AddMinutes(0.5) + winter, tracker.StatementsSince); // else what was last active in the hour told twice is missed
            tracker.AddStatements([Cursor("gap", 1, 1000)]);
        }

        tracker.AddLoad(At(71, winter, restarted ? T0.AddMinutes(30) : null));
        tracker.AddStatements([Cursor("after", 1, 1)]);

        Assert.Equal(["after"], tracker.Top(TimeSpan.FromMinutes(15), TopStatementSort.Cpu, StatementFilter.None, 10).Select(r => r.SqlId));
        Assert.Equal(restarted ? ["before", "after"] : ["gap", "before", "after"], tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 10).Select(r => r.SqlId));
    }

    /// <summary>
    /// Second pass of the review of R27, K1: the clock goes forward and a statement ran before it did, with its LAST_ACTIVE_TIME an
    /// hour earlier than the next look reads from. It was missed, and the hourly full read counted it into "last 5 min".
    /// </summary>
    [Theory]
    [InlineData(0)] // the page looked all the time
    [InlineData(8 * 60)] // it was closed over the night
    public void What_ran_before_the_clock_went_forward_is_read_at_the_next_look(double closedMinutes)
    {
        LoadCounters At(double minutes, int offset) => Counters(T0.AddMinutes(minutes).AddHours(offset)) with { Utc = T0.AddMinutes(minutes) };
        var tracker = new ServerLoadTracker();
        tracker.AddLoad(At(0, 1));
        tracker.Rebase(At(0, 1), []);
        var lastActive = T0.AddMinutes(0.4).AddHours(1); // winter time

        tracker.AddLoad(At(0.5 + closedMinutes, 2));
        Assert.True(ServerLoadMonitor.ActiveSince(tracker.StatementsSince!.Value) <= lastActive);
        tracker.AddStatements([]);
        tracker.AddLoad(At(1 + closedMinutes, 2));
        Assert.True(ServerLoadMonitor.ActiveSince(tracker.StatementsSince!.Value) <= T0.AddMinutes(0.5 + closedMinutes).AddHours(1)); // figures come late
        tracker.AddStatements([]);
        tracker.AddLoad(At(1.5 + closedMinutes, 2));
        Assert.Equal(T0.AddMinutes(1 + closedMinutes).AddHours(2), tracker.StatementsSince);
    }

    /// <summary>Second pass, K2: with literal SQL the new statements fill every look, and no known one was asked for again.</summary>
    [Fact]
    public void A_share_of_every_look_is_for_the_statements_to_ask_again()
    {
        var tracker = Started(Cursor("shared", 0, 0));
        Look(tracker, 30, Cursor("shared", 1, 1));
        tracker.AddInfo(["shared"], [new StatementInfo("shared", "SELECT 1", null, "APP")]);

        Look(tracker, ServerLoadTracker.InfoAge.TotalSeconds, [Cursor("shared", 2, 2), .. Enumerable.Range(0, 20).Select(i => Cursor($"literal{i:00}", 1, 100))]);

        var asked = tracker.SqlIdsWithoutInfo(10);
        Assert.Equal((10, "shared"), (asked.Count, asked[^1]));
        Assert.Equal(21, tracker.SqlIdsWithoutInfo(100).Count);
    }

    /// <summary>
    /// Code review of R27, 7: a figure beyond a long makes a statement unreadable, not gone. The hourly full read dropped it, and
    /// readable again it counted everything since loading.
    /// </summary>
    [Fact]
    public void A_statement_unreadable_for_a_while_counts_only_what_it_did_since()
    {
        static StatementCounters Unreadable(string sqlId) => new(sqlId, 1, 0, null);
        var tracker = Started(Cursor("held", 1000, 1000), Unreadable("never"), Cursor("below", 1000, 1000));

        Look(tracker, 3600, Unreadable("held"));
        Assert.True(tracker.FullReadDue);
        tracker.AddLoad(Counters(tracker.LastLookAt!.Value.AddSeconds(30)));
        tracker.AddStatements([Unreadable("held"), Unreadable("never"), Unreadable("below")], complete: true);
        Assert.Empty(tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 10));

        Look(tracker, 30, Cursor("held", 1010, 1020), Cursor("never", 5000, 5000), Cursor("below", 1005, 990)); // back from below zero: no reload
        Assert.Equal([("held", 20L)], tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 10).Select(r => (r.SqlId, r.Figures.CpuTime)));
        Look(tracker, 30, Cursor("never", 5001, 5003), Cursor("below", 1006, 995));
        Assert.Equal([("held", 20L), ("below", 5L), ("never", 3L)], tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 10).Select(r => (r.SqlId, r.Figures.CpuTime)));
    }

    /// <summary>
    /// Code review of R27, 3: a schema that begins to run a known statement was never learned. Asked for again once the info is
    /// old, after those without one; what was known stays although its cursor may be gone by now.
    /// </summary>
    [Fact]
    public void An_active_statement_with_old_info_is_asked_for_again_and_learns_another_schema()
    {
        var tracker = Started(Cursor("shared", 0, 0), Cursor("quiet", 0, 0), Cursor("new", 0, 0));
        Look(tracker, 30, Cursor("shared", 1, 90), Cursor("quiet", 1, 80));
        tracker.AddInfo(["shared", "quiet"], [new StatementInfo("shared", "SELECT 1", "Web", "APP_DEV"), new StatementInfo("quiet", "SELECT 2", null, "APP_DEV")]);
        Look(tracker, 30, Cursor("shared", 2, 180));
        Assert.Empty(tracker.SqlIdsWithoutInfo(10)); // not with every look

        Look(tracker, ServerLoadTracker.InfoAge.TotalSeconds, Cursor("shared", 3, 270), Cursor("new", 1, 1));
        Assert.Equal(["new", "shared"], tracker.SqlIdsWithoutInfo(10));
        tracker.AddInfo(["new", "shared"], [new StatementInfo("new", "SELECT 3", null, "APP_DEV"), new StatementInfo("shared", "SELECT 1", "Web", "APP_TEST")]);

        Assert.Empty(tracker.SqlIdsWithoutInfo(10));
        Assert.Equal(["shared"], tracker.Top(null, TopStatementSort.Cpu, new StatementFilter("app_test"), 10).Select(r => r.SqlId));
        Look(tracker, ServerLoadTracker.InfoAge.TotalSeconds, Cursor("shared", 4, 360));
        tracker.AddInfo(["shared"], [new StatementInfo("shared", "SELECT 1", null, null)]); // its cursors are gone just now
        Assert.Equal("APP_TEST, APP_DEV", tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 1).Single().Info!.Schema);
    }

    /// <summary>Review 3.84.0 app statements, AS12: literal SQL makes new SQL_IDs with every look; an hour of them had no limit.</summary>
    [Fact]
    public void The_looks_of_an_hour_hold_a_bounded_number_of_lines_and_keep_the_most_expensive()
    {
        var tracker = new ServerLoadTracker(maxStatements: 10);
        tracker.AddLoad(Counters(T0));
        tracker.Rebase(Counters(T0), []);
        for (var look = 0; look < 20; look++)
        {
            Look(tracker, 30, [Cursor("app", look + 1, (look + 1) * 1000), .. Enumerable.Range(0, 9).Select(i => Cursor($"literal{look}-{i}", 1, 10 + look))]);
            Assert.InRange(tracker.LookLines, 1, 10 * ServerLoadTracker.LookFactor);
        }

        Assert.Equal(("app", 20L), tracker.Top(TimeSpan.FromHours(1), TopStatementSort.Cpu, StatementFilter.None, 1).Select(r => (r.SqlId, r.Figures.Executions)).Single());
    }

    [Fact]
    public void Sorted_per_execution_a_statement_not_executed_yet_comes_last_and_ties_go_by_sql_id()
    {
        var tracker = Started(Cursor("b", 0, 0), Cursor("a", 0, 0), Cursor("c", 0, 0), Cursor("z", 0, 0));
        Look(tracker, 30,
            Cursor("b", 2, 400), // 200 per execution
            Cursor("a", 4, 800), // 200 per execution
            Cursor("c", 0, 5000), // still running, not executed to the end: 0
            Cursor("z", 1, 300));

        var top = tracker.Top(null, TopStatementSort.CpuPerExecution, StatementFilter.None, 3);

        Assert.Equal(["z", "a", "b"], top.Select(r => r.SqlId));
    }

    [Fact]
    public void A_filter_matches_parts_of_schema_and_module_and_never_a_statement_without_info()
    {
        var tracker = Started(Cursor("app", 0, 0), Cursor("batch", 0, 0), Cursor("unknown", 0, 0));
        Look(tracker, 30, Cursor("app", 1, 10), Cursor("batch", 1, 20), Cursor("unknown", 1, 30));
        tracker.AddInfo(["app", "batch", "unknown"],
            [new StatementInfo("app", "SELECT 1", "Shop.Api", "SHOP"), new StatementInfo("batch", "SELECT 2", "SQL*Plus", "SHOP_BATCH")]);

        Assert.Equal(["app"], tracker.Top(null, TopStatementSort.Cpu, new StatementFilter(" shop ", "API"), 10).Select(r => r.SqlId));
        Assert.Equal(["batch", "app"], tracker.Top(null, TopStatementSort.Cpu, new StatementFilter("shop"), 10).Select(r => r.SqlId));
        Assert.Equal(3, tracker.Top(null, TopStatementSort.Cpu, new StatementFilter(" ", ""), 10).Count);
        // Every word somewhere, as in every search box (review 3.70.0, B8: the whole text had to stand as typed).
        Assert.Equal(["batch"], tracker.Top(null, TopStatementSort.Cpu, new StatementFilter("batch shop", "plus sql"), 10).Select(r => r.SqlId));
    }

    /// <summary>Review 3.84.0 app statements, AS5: only the last schema by name counted, a filter on another found nothing.</summary>
    [Theory]
    [InlineData("app_dev", null, true)]
    [InlineData("app_test", null, true)]
    [InlineData("app_dev", "job", true)]
    [InlineData("app_test", "job", false)] // the job runs in the other schema
    public void A_filter_finds_a_statement_by_each_schema_and_module_that_ran_it(string schema, string? module, bool found)
    {
        var info = new StatementInfo("a", "SELECT 1", [new("APP_DEV", "Job"), new("APP_TEST", "Web")]);

        Assert.Equal(found, new StatementFilter(schema, module).Matches(info));
        Assert.Equal(("APP_DEV, APP_TEST", "Job, Web"), (info.Schema, info.Module));
    }

    [Fact]
    public void Info_is_asked_for_once_per_statement_the_most_expensive_first_even_if_it_was_gone()
    {
        var tracker = Started(Cursor("cheap", 0, 0), Cursor("dear", 0, 0), Cursor("mid", 0, 0));
        Look(tracker, 30, Cursor("cheap", 1, 1), Cursor("dear", 1, 100), Cursor("mid", 1, 50));

        Assert.Equal(["dear", "mid"], tracker.SqlIdsWithoutInfo(2));

        tracker.AddInfo(["dear", "mid"], [new StatementInfo("dear", "SELECT", null, "APP")]); // "mid" left the shared pool

        Assert.Equal(["cheap"], tracker.SqlIdsWithoutInfo(10));
        Assert.Null(tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 10).Single(r => r.SqlId == "mid").Info);
    }

    /// <summary>
    /// Review 3.84.0 app statements, AS6: a statement asked for while its cursor was gone from V$SQL stayed without a schema, and
    /// out of every filter, although it ran on.
    /// </summary>
    [Fact]
    public void A_statement_without_a_schema_is_asked_for_again_once_it_ran_again()
    {
        var tracker = Started(Cursor("gone", 0, 0), Cursor("evicted", 0, 0), Cursor("known", 0, 0), Cursor("new", 0, 0));
        Look(tracker, 30, Cursor("gone", 1, 9), Cursor("evicted", 1, 8), Cursor("known", 1, 7));
        tracker.AddInfo(["gone", "evicted", "known"], [new StatementInfo("evicted", "SELECT 1", null, null), new StatementInfo("known", "SELECT 2", null, "APP")]);
        Assert.Empty(tracker.SqlIdsWithoutInfo(10)); // not with every look

        Look(tracker, 60, Cursor("gone", 2, 90), Cursor("evicted", 2, 80), Cursor("known", 2, 70), Cursor("new", 1, 1));

        Assert.Equal(["new", "gone", "evicted"], tracker.SqlIdsWithoutInfo(10)); // the new ones first
        tracker.AddInfo(["new", "gone", "evicted"], [new StatementInfo("new", "SELECT 3", null, "APP"), new StatementInfo("evicted", "SELECT 1", null, "APP")]);
        Assert.Empty(tracker.SqlIdsWithoutInfo(10));
        Assert.Contains("evicted", tracker.Top(null, TopStatementSort.Cpu, new StatementFilter("app"), 10).Select(r => r.SqlId));
    }

    [Fact]
    public void Past_the_limit_the_cheapest_statements_leave_with_their_text()
    {
        var tracker = new ServerLoadTracker(maxStatements: 10);
        tracker.AddLoad(Counters(T0));
        tracker.Rebase(Counters(T0), []);
        tracker.AddLoad(Counters(T0.AddSeconds(30)));

        tracker.AddStatements([.. Enumerable.Range(1, 12).Select(i => Cursor($"s{i:00}", 1, i))]);

        // Review of WP-75: down to nine tenths, the most expensive kept.
        Assert.Equal(Enumerable.Range(4, 9).Select(i => $"s{i:00}").Reverse(), tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 100).Select(r => r.SqlId));
        Assert.Equal(12, tracker.SqlIdsWithoutInfo(100).Count); // all of them are still in the window: their text is asked for
    }

    [Fact]
    public void The_list_is_computed_once_per_look()
    {
        var tracker = Started(Cursor("a", 0, 0));
        Look(tracker, 30, Cursor("a", 1, 10));

        var first = tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 10);

        Assert.Same(first, tracker.Top(null, TopStatementSort.Cpu, new StatementFilter(), 10));
        Look(tracker, 30, Cursor("a", 2, 20));
        Assert.Equal(20, Assert.Single(tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 10)).Figures.CpuTime);
    }

    [Fact]
    public void Every_hour_a_full_read_drops_the_cursors_gone_and_one_coming_back_counts_from_zero()
    {
        var tracker = Started(Cursor("kept", 10, 100), Cursor("gone", 50, 5000));
        Assert.False(tracker.FullReadDue);
        Look(tracker, 3600);
        Assert.True(tracker.FullReadDue);

        tracker.AddLoad(Counters(tracker.LastLookAt!.Value.AddSeconds(30)));
        tracker.AddStatements([Cursor("kept", 11, 110)], complete: true); // "gone" left V$SQLSTATS
        Assert.False(tracker.FullReadDue);
        Look(tracker, 30, Cursor("gone", 2, 40)); // loaded again: its figures since then

        Assert.Equal([("gone", 40L), ("kept", 10L)], tracker.Top(null, TopStatementSort.Cpu, StatementFilter.None, 10).Select(r => (r.SqlId, r.Figures.CpuTime)));
    }

    [Fact]
    public void A_statement_trimmed_from_since_opened_but_still_in_a_window_gets_its_text()
    {
        var tracker = new ServerLoadTracker(maxStatements: 2);
        tracker.AddLoad(Counters(T0));
        tracker.Rebase(Counters(T0), []);
        tracker.AddLoad(Counters(T0.AddSeconds(30)));
        tracker.AddStatements([Cursor("busy", 1000, 1), Cursor("dear", 1, 500), Cursor("mid", 1, 50)]); // "busy" is the cheapest by CPU

        Assert.Contains("busy", tracker.SqlIdsWithoutInfo(10));
        tracker.AddInfo(["busy"], [new StatementInfo("busy", "SELECT 1", null, "APP")]);

        var top = tracker.Top(TimeSpan.FromMinutes(5), TopStatementSort.Executions, StatementFilter.None, 10);
        Assert.Equal(("busy", "SELECT 1"), (top[0].SqlId, top[0].Info?.Text)); // sorted by executions it leads the window
    }

    [Fact]
    public void A_text_kept_for_a_window_goes_when_its_statement_left_the_window_too()
    {
        var tracker = new ServerLoadTracker(maxStatements: 2);
        tracker.AddLoad(Counters(T0));
        tracker.Rebase(Counters(T0), []);
        tracker.AddLoad(Counters(T0.AddSeconds(30)));
        tracker.AddStatements([Cursor("busy", 1000, 1), Cursor("dear", 1, 500), Cursor("mid", 1, 50)]);
        tracker.AddInfo(["busy", "dear", "mid"], [.. new[] { "busy", "dear", "mid" }.Select(id => new StatementInfo(id, "SELECT", null, "APP"))]);
        Assert.Equal(3, tracker.InfoCount); // "busy" and "mid" left „since opened“ but are still in the window

        Look(tracker, 3600); // an hour later the window holds nothing of it any more

        // Third review of WP-75: with literal SQL the texts would pile up again – only "dear" of „since opened“ keeps its text.
        Assert.Equal(1, tracker.InfoCount);
    }
}
