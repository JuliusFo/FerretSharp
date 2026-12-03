using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>The age of open write transactions on the workspace chips and in the connection switcher (WP-39).</summary>
public sealed class TransactionAgeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The read-only snapshot of a locked workspace holds no locks and does not count; the oldest write transaction does, and
    /// it warns after ten minutes.
    /// </summary>
    [Fact]
    public void The_oldest_write_transaction_counts_a_read_only_snapshot_does_not()
    {
        TransactionInfo?[] transactions =
        [
            null,
            TransactionInfo.None,
            new(TransactionMode.ReadOnly, Now.AddHours(-2)),
            new(TransactionMode.ReadWrite, Now.AddMinutes(-12)),
            new(TransactionMode.ReadWrite, Now.AddMinutes(-3)),
        ];

        var oldest = TransactionAge.Oldest(transactions, Now);

        Assert.Equal(TimeSpan.FromMinutes(12), oldest);
        Assert.Equal("12 min", TransactionAge.Text(oldest!.Value));
        Assert.True(TransactionAge.IsLong(oldest));
        Assert.Null(TransactionAge.Oldest(transactions[..3], Now));
        Assert.Equal("< 1 min", TransactionAge.Text(TimeSpan.FromSeconds(40)));
    }

    /// <summary>
    /// E2E WP-39: an UPDATE from the SQL editor writes without grid rows – the chip's line names the action, as the status
    /// bar does, instead of "0 pending · 0 written" alone.
    /// </summary>
    [Fact]
    public void The_chip_line_names_uncommitted_actions_besides_the_rows()
    {
        var transaction = new TransactionInfo(TransactionMode.ReadWrite, Now.AddMinutes(-3));
        var update = new WriteAction(Guid.NewGuid(), WriteActionKind.Statement, "UPDATE KUNDEN", 1, Now);

        Assert.Equal("Tx seit 3 min · 0 ausstehend · 0 geschrieben · 1 Aktion nicht committet",
            TransactionAge.Line(new EditSummary(0, 0, transaction, [update]), Now));
        Assert.Equal(TransactionAge.Counts(new EditSummary(2, 0, transaction, []), Now), TransactionAge.Line(new EditSummary(2, 0, transaction, []), Now));
    }
}
