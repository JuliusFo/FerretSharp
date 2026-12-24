using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;

namespace FerretSharp.Core.Tests.Design;

/// <summary>
/// Where a target of a rollout stands (code review of R18, from its random test): changes of drops, renames and adds made at
/// random – the same ones in every run –, each stopped after every statement and planned anew. What counts is which data stands
/// under which name in the end: a wrong guess drops a column with its rows, or leaves the old one under the new name.
/// </summary>
public class RolloutStandTests
{
    private static readonly string[] Names = ["A", "B", "C", "D", "E", "F"];

    /// <summary>Of another type family each: what a column is can be told, whatever else differs there.</summary>
    private static readonly ColumnInfo[] Types =
    [
        Of("NUMBER") with { Precision = 10, Scale = 0 }, Of("VARCHAR2") with { Length = 20, CharSemantics = true }, Of("DATE"), Of("RAW") with { Length = 20 }, Of("BINARY_DOUBLE"),
        Of("BLOB"), Of("INTERVAL YEAR(2) TO MONTH"), Of("ROWID"), Of("BINARY_FLOAT"), Of("CLOB"), Of("XMLTYPE"), Of("INTERVAL DAY(2) TO SECOND(6)"),
    ];

    private static ColumnInfo Of(string type) => new("", type, null, false, null, null, true, false, null, 0);

    private static TableDetails Table(string owner, IEnumerable<ColumnInfo> columns) => new(new TableSummary(owner, "T", TableKind.Table), [.. columns], [], [], false);

    private static ColumnInfo Drifted(Random random, ColumnInfo column) => random.Next(3) switch
    {
        0 => column with { Default = "NULL || ''" },
        1 => column with { Nullable = false },
        _ => column.Length is { } length ? column with { Length = length + 5 } : column.Precision is { } digits ? column with { Precision = digits + 2 } : column,
    };

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)] // the columns there are in another order
    [InlineData(false, true, false)] // … have another default, length or NULL
    [InlineData(false, true, true)] // … and one is missing
    public void A_target_goes_on_with_the_right_columns_from_every_stop(bool shuffled, bool drifted, bool lacking)
    {
        var changes = 0;
        for (var seed = 0; seed < 1500; seed++)
        {
            var random = new Random(seed);
            var before = Names.Take(random.Next(2, 6)).Select((n, i) => Types[i] with { Name = n }).ToList();
            var taken = new HashSet<string>();
            var drafts = new Dictionary<string, ColumnDraft>();
            foreach (var column in before.OrderBy(_ => random.Next()).ToList())
            {
                var to = random.Next(4) switch { 0 => null, 1 => Names[random.Next(Names.Length)], _ => column.Name };
                drafts[column.Name] = to is not null && taken.Add(to) ? new ColumnDraft(column.Name, column with { Name = to }) : new ColumnDraft(column.Name, column, Dropped: true);
            }

            var draft = new TableDraft([.. before.Select(c => drafts[c.Name]),
                .. Names.Where(n => random.Next(4) == 0 && taken.Add(n)).Select((n, i) => new ColumnDraft(null, Types[6 + i] with { Name = n, Comment = "neu" }))]);
            var change = new TableChange(Table("DEV", before), [], draft);
            if (TableDesign.Plan(DesignContext.Of(change.Before), draft, DataFacts.None) is not { CanRun: true })
            {
                continue; // no column left, or nothing to do
            }

            changes++;
            IEnumerable<ColumnInfo> start = drifted ? [.. before.Select(c => random.Next(2) == 0 ? Drifted(random, c) : c)] : before;
            start = lacking ? [.. start.Where(c => c.Name != before[seed % before.Count].Name)] : shuffled ? [.. start.OrderBy(_ => random.Next())] : [.. start];
            var expected = draft.Columns.Where(c => !c.Dropped && (c.IsNew || start.Any(s => s.Name == c.Original))).ToDictionary(c => c.Column.Name, c => c.Original ?? "new");

            var fresh = new Target(start);
            var laid = TableRollout.Onto(change, fresh.Table.Table, []);
            if (laid.Conflicts.Count > 0)
            {
                Assert.True(lacking, $"seed {seed}: {string.Join(" ", laid.Conflicts)}");
                continue;
            }

            var plan = TableDesign.Plan(fresh.Table.Context, laid.Draft!, DataFacts.None);
            if (plan.Problems.Count > 0)
            {
                Assert.True(lacking, $"seed {seed}: {string.Join(" ", plan.Problems)}"); // no visible column would be left there
                continue;
            }

            for (var stop = 0; stop <= plan.Steps.Count; stop++)
            {
                var target = new Target(start);
                target.Run(plan.Steps.Take(stop), laid.Draft!);
                var rest = TableRollout.Onto(change, target.Table.Table, []);
                Assert.True(rest.Conflicts.Count == 0, $"seed {seed}, stopped after {stop}: {string.Join(" ", rest.Conflicts)}\n{string.Join("\n", plan.Statements)}");
                target.Run(TableDesign.Plan(target.Table.Context, rest.Draft!, DataFacts.None).Steps, rest.Draft!);

                Assert.True(expected.Count == target.Holds.Count && expected.All(e => target.Holds.GetValueOrDefault(e.Key) == e.Value),
                    $"seed {seed}, stopped after {stop}: {string.Join(", ", target.Holds)}\n{string.Join("\n", plan.Statements)}");
            }
        }

        Assert.True(changes > 1000, $"only {changes} changes");
    }

    /// <summary>Two pairs swapped in one change: the second takes FS_RENAME_2, and its columns may step aside in another order.</summary>
    [Fact]
    public void Two_swaps_go_on_from_the_middle_of_either()
    {
        var before = Names.Take(4).Select((n, i) => Types[i] with { Name = n }).ToList();
        var change = new TableChange(Table("DEV", before), [], new TableDraft([.. before.Zip(["B", "A", "D", "C"], (c, to) => new ColumnDraft(c.Name, c with { Name = to }))]));
        IEnumerable<ColumnInfo> start = [.. before.AsEnumerable().Reverse()];
        var laid = TableRollout.Onto(change, Table("TEST", start), []);
        var plan = TableDesign.Plan(new Target(start).Table.Context, laid.Draft!, DataFacts.None);
        for (var stop = 0; stop <= plan.Steps.Count; stop++)
        {
            var target = new Target(start);
            target.Run(plan.Steps.Take(stop), laid.Draft!);
            var rest = TableRollout.Onto(change, target.Table.Table, []);
            Assert.Empty(rest.Conflicts);
            target.Run(TableDesign.Plan(target.Table.Context, rest.Draft!, DataFacts.None).Steps, rest.Draft!);
            Assert.Equal("A=B B=A C=D D=C", string.Join(" ", target.Holds.OrderBy(h => h.Key).Select(h => $"{h.Key}={h.Value}")));
        }
    }

    /// <summary>A table there, and under which name the data of which column stands.</summary>
    private sealed class Target(IEnumerable<ColumnInfo> columns)
    {
        public SimulatedTable Table { get; } = new(RolloutStandTests.Table("TEST", columns), [], []);

        public Dictionary<string, string> Holds { get; } = columns.ToDictionary(c => c.Name, c => c.Name);

        public void Run(IEnumerable<DdlStep> steps, TableDraft draft)
        {
            foreach (var step in steps)
            {
                Table.Run(step, draft);
                switch (step.Kind)
                {
                    case DdlStepKind.DropColumn:
                        Holds.Remove(step.Target!.Name);
                        break;
                    case DdlStepKind.AddColumn:
                        Holds[step.Target!.Name] = "new";
                        break;
                    case DdlStepKind.RenameColumn:
                        Holds.Remove(step.Target!.Name, out var column);
                        Holds[step.Target.To!] = column!;
                        break;
                }
            }
        }
    }
}
