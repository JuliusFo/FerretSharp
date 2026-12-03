using FerretSharp.Core.Connections;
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
}
