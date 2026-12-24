using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>The one run of a SQL or LINQ tab (deep review 3.83.0 SQL run, B2).</summary>
public sealed class RunSlotTests
{
    [Fact]
    public void A_second_start_waits_for_the_end_of_the_first_and_a_late_end_does_not_free_the_next()
    {
        var slot = new RunSlot();
        var first = slot.TryStart()!;
        Assert.Null(slot.TryStart());

        slot.Abandon(); // the tab was closed: the first still winds down
        var second = slot.TryStart()!;
        first.Dispose();

        Assert.True(first.IsCancelled);
        Assert.True(slot.IsBusy);
        Assert.False(second.IsCancelled);
        second.Dispose();
        second.Cancel(); // a click on its way: nothing left to stop
        Assert.False(slot.IsBusy);
        Assert.False(second.IsCancelled);
    }
}
