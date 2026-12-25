using FerretSharp.Core.Audit;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Code review 2026-10-28: "Reload" and the reload after a run that stopped halfway read at the same time – the earlier
/// one finishing last left the state from before the run, and its end freed "Reload" while the later one still read.
/// </summary>
public sealed class AuditReadTests
{
    private static readonly AuditState WithAuditTable = new(new TableDetails(new TableSummary("SHOP", "AUDIT_KUNDE", TableKind.Table), [], [], [], false), null);

    private static readonly AuditNames Names = new(new TableRef("SHOP", "AUDIT_KUNDE"), "TRG_AUDIT_KUNDE");

    [Fact]
    public void An_earlier_read_finishing_last_changes_nothing()
    {
        var read = new AuditRead();
        var reload = read.Begin(Names);
        var afterRun = read.Begin(Names);

        Assert.True(read.End(afterRun, succeeded: true, WithAuditTable));
        Assert.False(read.End(reload, succeeded: true, AuditState.None));

        Assert.Same(WithAuditTable, read.StateFor(Names));
        Assert.False(read.Reading);
    }

    [Fact]
    public void An_earlier_read_finishing_first_leaves_the_later_one_reading()
    {
        var read = new AuditRead();
        var reload = read.Begin(Names);
        var afterRun = read.Begin(Names);

        Assert.False(read.End(reload, succeeded: false, null));

        Assert.True(read.Reading);
        Assert.Null(read.StateFor(Names));
        Assert.False(read.UnreadFor(Names));
    }

    [Fact]
    public void A_failed_read_stays_unread_while_reading_again()
    {
        var read = new AuditRead();
        read.End(read.Begin(Names), succeeded: false, null);
        Assert.True(read.UnreadFor(Names));

        var again = read.Begin(Names);
        Assert.True(read.UnreadFor(Names));
        Assert.True(read.Reading);

        read.End(again, succeeded: true, null);
        Assert.False(read.UnreadFor(Names));
        Assert.Same(AuditState.None, read.StateFor(Names));
    }

    [Fact]
    public void Without_a_template_nothing_is_known_and_a_running_read_is_dropped()
    {
        var read = new AuditRead();
        Assert.False(read.UnreadFor(Names)); // nothing read yet: a new table

        var running = read.Begin(Names);
        read.WithoutTemplate();

        Assert.True(read.UnreadFor(Names));
        Assert.False(read.Reading);
        Assert.False(read.End(running, succeeded: true, WithAuditTable));
        Assert.Null(read.StateFor(Names));

        var once = read.Begin(Names); // the template turned up: still unknown while reading by it
        Assert.True(read.UnreadFor(Names));
        read.End(once, succeeded: true, WithAuditTable);
        Assert.False(read.UnreadFor(Names));
    }

    /// <summary>
    /// Backlog (code review of small-audit-load-failure): a template replaced by one with other names while the designer is open
    /// planned with what the old names had found – a second audit table, or CREATE TABLE for one the schema has.
    /// </summary>
    [Theory]
    [InlineData("KUNDE_HIST", "TRG_AUDIT_KUNDE")]
    [InlineData("AUDIT_KUNDE", "KUNDE_AUD")]
    public void What_was_read_by_other_names_is_unread(string auditTable, string trigger)
    {
        var read = new AuditRead();
        read.End(read.Begin(Names), succeeded: true, WithAuditTable);
        var others = new AuditNames(new TableRef("SHOP", auditTable), trigger);

        Assert.Null(read.StateFor(others));
        Assert.True(read.UnreadFor(others));
        Assert.Null(AuditDesignRules.HasAuditTable(newTable: false, templateMissing: false, read.StateFor(others)));

        // The old names again, or a template that cannot be used at the moment: what was read holds. Another file, same names, too.
        Assert.Same(WithAuditTable, read.StateFor(Names with { Problems = ["x"] }));
        Assert.Same(WithAuditTable, read.StateFor(null));

        read.End(read.Begin(others), succeeded: true, null); // "Reload"
        Assert.Same(AuditState.None, read.StateFor(others));
        Assert.False(read.UnreadFor(others));
    }
}
