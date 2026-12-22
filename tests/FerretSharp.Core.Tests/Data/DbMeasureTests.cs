using FerretSharp.Core.Data;

namespace FerretSharp.Core.Tests.Data;

public sealed class DbMeasureTests
{
    [Fact]
    public async Task An_action_counts_its_statements_also_in_work_it_starts_and_for_the_action_it_was_begun_in()
    {
        using var connect = DbMeasure.Begin(DbAction.Connect);
        DbUse inner;
        using (var model = DbMeasure.Begin(DbAction.ModelLoad))
        {
            await Task.Run(() =>
            {
                DbMeasure.CountStatement();
                DbMeasure.CountFetched(rows: 120, furtherRoundTrips: 2);
            }, TestContext.Current.CancellationToken);
            DbMeasure.CountSessionOpened();
            Assert.Same(model, DbMeasure.Current);
            inner = model.Use;
        }

        DbMeasure.CountStatement(); // the inner action has ended: this is the outer one's alone

        Assert.Same(connect, DbMeasure.Current);
        Assert.Equal(new DbUse(1, 3, 120, 1, TimeSpan.Zero), inner);
        Assert.Equal(new DbUse(2, 4, 120, 1, TimeSpan.Zero), connect.Use);
    }

    [Fact]
    public async Task Work_started_without_the_flow_and_calls_after_the_end_count_nothing()
    {
        var measure = DbMeasure.Begin(DbAction.Rows);
        Task ahead;
        using (ExecutionContext.SuppressFlow())
        {
            ahead = Task.Run(DbMeasure.CountSessionOpened, TestContext.Current.CancellationToken); // a session opened ahead (WP-86)
        }

        await ahead;
        var ended = new TaskCompletionSource();
        var late = Task.Run(async () =>
        {
            await ended.Task;
            DbMeasure.CountStatement();
        }, TestContext.Current.CancellationToken);
        measure.Dispose();
        ended.SetResult();
        await late;

        Assert.Equal(DbUse.None, measure.Use);
        Assert.Null(DbMeasure.Current);
    }

    /// <summary>
    /// Work an action started and that outlives it (the model load runs on) carries the ended measure in its flow: it is
    /// no longer the current one – the session would name a wait for it – and a measure begun there does not hang on it
    /// (Review WP-86, 1).
    /// </summary>
    [Fact]
    public async Task An_ended_measure_is_not_current_in_work_that_outlives_it()
    {
        var started = new TaskCompletionSource();
        var ended = new TaskCompletionSource();
        Task<(DbMeasure? Current, DbMeasure? InNew, DbMeasure? AfterNew)> outliving;
        using (DbMeasure.Begin(DbAction.ModelLoad))
        {
            outliving = Task.Run(async () =>
            {
                started.SetResult();
                await ended.Task;
                var current = DbMeasure.Current;
                DbMeasure? inNew;
                using (DbMeasure.Begin(DbAction.Rows))
                {
                    inNew = DbMeasure.Current;
                }

                return (current, inNew, DbMeasure.Current);
            }, TestContext.Current.CancellationToken);
            await started.Task;
        }

        ended.SetResult();
        var (current, inNew, afterNew) = await outliving;

        Assert.Null(current);
        Assert.Equal(DbAction.Rows, inNew?.Action);
        Assert.Null(afterNew);
    }

    /// <summary>Each step counts what the measure counted while it ran; finishing ends the last one (WP-86: the schema check's steps).</summary>
    [Fact]
    public void Steps_count_what_happened_while_each_ran()
    {
        using var measure = DbMeasure.Begin(DbAction.SchemaCheck);
        var steps = new DbSteps(measure);

        steps.Start("Reading tables");
        DbMeasure.CountStatement();
        DbMeasure.CountFetched(rows: 412, furtherRoundTrips: 2);
        steps.Start("Comparing tabs");
        steps.Start("Reading keys");
        DbMeasure.CountStatement();
        var finished = steps.Finish();

        Assert.Equal(
            [("Reading tables", new DbUse(1, 3, 412, 0, TimeSpan.Zero)), ("Comparing tabs", DbUse.None), ("Reading keys", new DbUse(1, 1, 0, 0, TimeSpan.Zero))],
            finished.Select(s => (s.Name, s.Db)));
        Assert.Equal(finished, steps.Finish()); // nothing running any more: no further step
    }

    /// <summary>The log names only what happened: a step that opened the session sent no statement of its own.</summary>
    [Theory]
    [InlineData(0, 0, 0, 0, 0, "no statements")]
    [InlineData(0, 0, 0, 0, 9, "no statements")] // a wait too short to name leaves nothing to say (Review WP-86, 3)
    [InlineData(0, 0, 0, 1, 0, "1 session opened")]
    [InlineData(0, 1, 0, 0, 0, "~1 round trip")]
    [InlineData(1, 1, 1, 0, 9, "1 statement, ~1 round trip, 1 row")]
    [InlineData(3, 4, 120, 1, 340, "3 statements, ~4 round trips, 120 rows, 1 session opened, 340 ms waiting for the session")]
    public void The_use_names_what_happened(int statements, int roundTrips, long rows, int sessions, int waitedMs, string expected) =>
        Assert.Equal(expected, new DbUse(statements, roundTrips, rows, sessions, TimeSpan.FromMilliseconds(waitedMs)).Describe());
}
