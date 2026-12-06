using FerretSharp.Core.Audit;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// What a designer change comes to on another connection (WP-105): the planner's own decisions – the table there, the
/// state, the reach there, the audit part and the tablespaces there. How the change is laid onto the table is
/// <c>TableRolloutTests</c> (Core).
/// </summary>
public sealed class RolloutPlannerTests
{
    private static readonly ColumnInfo Id = new("ID", "NUMBER", null, false, 10, 0, false, false, null, 1);
    private static readonly ColumnInfo Name = new("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2);
    private static readonly ColumnInfo Budget = new("BUDGET", "NUMBER", null, false, 12, 2, true, false, null, 0);
    private static readonly AuditTemplate Template = AuditTemplates.Default;

    private static TableDetails Table(string owner, params ColumnInfo[] columns) =>
        new(new TableSummary(owner, "PROJEKT", TableKind.Table), columns, ["ID"], [], false);

    private static readonly TableDetails Dev = Table("DEV", Id, Name);

    private static TableDraft Draft(TableDetails table, params ColumnDraft[] changes)
    {
        var columns = table.Columns.Select(c => changes.FirstOrDefault(d => d.Original == c.Name) ?? new ColumnDraft(c.Name, c)).ToList();
        columns.AddRange(changes.Where(d => d.IsNew));
        return new TableDraft(columns);
    }

    private static TableChange AddBudget(bool audit = false, bool auditCreated = false) =>
        new(Dev, [], Draft(Dev, new ColumnDraft(null, Budget)), Audit: audit, AuditCreated: auditCreated);

    private static RolloutRead Read(TableDetails? table, Tablespaces? tablespaces = null, RolloutAudit? audit = null) =>
        new(new TableRef("TEST", "PROJEKT"), table, [], [], [], SchemaNames.None, tablespaces ?? Tablespaces.None, new Dictionary<TableRef, TableDetails>(), [])
        {
            Audit = audit,
        };

    private static RolloutCheck Check(TableChange change, RolloutRead read, bool createAudit = true) =>
        RolloutPlanner.Check(change, read, DataFacts.None, DataFacts.None, createAudit);

    [Theory]
    [InlineData("DEV", "TEST")] // the schema the connection shows: the one the other shows
    [InlineData("SHARED", "SHARED")] // another owner's table stays that owner's
    public void The_table_there_is_in_the_schema_the_other_connection_shows(string owner, string expected)
    {
        var table = Table(owner, Id, Name);
        var change = new TableChange(table, [], Draft(table, new ColumnDraft(null, Budget)));

        Assert.Equal(new TableRef(expected, "PROJEKT"), RolloutPlanner.TargetOf(change, "DEV", "TEST"));
    }

    [Theory]
    [InlineData("missing", RolloutState.TableMissing)]
    [InlineData("without", RolloutState.ToDo)]
    [InlineData("with", RolloutState.Same)]
    public void A_column_the_change_adds_is_added_where_it_is_missing(string there, RolloutState expected)
    {
        var table = there switch
        {
            "missing" => null,
            "without" => Table("TEST", Id, Name),
            _ => Table("TEST", Id, Name, Budget),
        };

        var check = Check(AddBudget(), Read(table));

        Assert.Equal(expected, check.State);
        Assert.Equal(expected == RolloutState.ToDo, check.CanRun);
        Assert.All(check.Steps, s => Assert.Contains("\"TEST\".\"PROJEKT\"", s.Sql, StringComparison.Ordinal));
    }

    [Fact]
    public void A_column_the_change_alters_that_is_missing_there_is_a_conflict_and_does_not_run()
    {
        var change = new TableChange(Dev, [], Draft(Dev, new ColumnDraft("NAME", Name with { Length = 100 })));

        var check = Check(change, Read(Table("TEST", Id)));

        Assert.Equal(RolloutState.Conflict, check.State);
        Assert.False(check.CanRun);
        Assert.NotEmpty(check.Conflicts);
    }

    [Fact]
    public void A_column_made_longer_here_that_is_longer_still_there_would_shorten_it_there_which_changes()
    {
        var change = new TableChange(Dev, [], Draft(Dev, new ColumnDraft("NAME", Name with { Length = 100 })));
        Assert.Equal(ChangeReach.Extending, change.Reach);

        var check = Check(change, Read(Table("TEST", Id, Name with { Length = 200 })));

        Assert.Equal(ChangeReach.Changing, check.Reach);
        Assert.NotEmpty(check.Differences);
    }

    [Theory]
    // change had audit, audit table created by it, may create, audit table there → audit steps
    [InlineData(false, false, true, true, false)] // the change had no audit part
    [InlineData(true, false, true, true, true)] // kept in step there
    [InlineData(true, false, true, false, false)] // none there, the change did not create one
    [InlineData(true, true, true, false, true)] // created there too
    [InlineData(true, true, false, false, false)] // created here, but audit tables may not be created
    public void The_audit_table_there_is_kept_in_step_and_created_only_if_the_change_created_one(bool audit, bool auditCreated, bool createAudit,
        bool auditTableThere, bool expected)
    {
        var target = Table("TEST", Id, Name);
        var names = Template.NamesFor(target.Table.Ref);
        var state = auditTableThere
            ? new AuditState(new TableDetails(new TableSummary("TEST", names.AuditTable.Name, TableKind.Table), Template.TableFor(target.Table.Ref, target.Columns).Columns, [], [], false),
                new AuditTriggerState(target.Table.Ref, true, true, Template.TriggerFor(target.Table.Ref, target.Columns).Columns))
            : AuditState.None;

        var check = Check(AddBudget(audit, auditCreated), Read(target, audit: new RolloutAudit(Template, [], state)), createAudit);

        Assert.Equal(RolloutState.ToDo, check.State);
        Assert.Equal(expected, check.Steps.Any(s => s.Sql.Contains(names.AuditTable.Name, StringComparison.Ordinal)));
    }

    [Fact]
    public void A_broken_audit_template_there_stops_the_run_as_in_the_designer()
    {
        var check = Check(AddBudget(audit: true), Read(Table("TEST", Id, Name), audit: new RolloutAudit(null, ["line 3: no trigger"], AuditState.None)));

        Assert.False(check.CanRun);
        Assert.Contains("line 3: no trigger", check.Problems);
    }

    [Fact]
    public void A_new_table_goes_where_the_schema_there_puts_its_tables()
    {
        var created = new NewTable("DEV", "PROJEKT", null, "DEV_DATA");
        var empty = new TableDetails(new TableSummary("DEV", "", TableKind.Table), [], [], [], false);
        var change = new TableChange(empty, [], new TableDraft([new ColumnDraft(null, Id), new ColumnDraft(null, Name)]), created);
        var tablespaces = new Tablespaces(["TEST_DATA", "USERS"], "USERS", null, [], [], [new TablespaceUse("TEST_DATA", 7)]);

        var check = Check(change, Read(null, tablespaces));

        Assert.True(check.CanRun);
        var create = Assert.Single(check.Steps, s => s.Sql.StartsWith("CREATE TABLE", StringComparison.Ordinal));
        Assert.Contains("\"TEST\".\"PROJEKT\"", create.Sql, StringComparison.Ordinal);
        Assert.Contains("TEST_DATA", create.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("DEV", create.Sql, StringComparison.Ordinal);
    }
}
