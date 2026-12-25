using FerretSharp.Core.Agent;

namespace FerretSharp.Core.Tests.Agent;

public sealed class AgentCallLogTests
{
    /// <summary>An agent may call for days: only the latest calls stay in memory, the total goes on counting.</summary>
    [Fact]
    public void Only_the_latest_calls_are_kept_newest_first()
    {
        var log = new AgentCallLog();
        for (var i = 0; i <= AgentCallLog.Capacity; i++)
        {
            log.Add(new AgentCall(DateTimeOffset.UnixEpoch, $"call {i}", null, null, TimeSpan.Zero, null));
        }

        Assert.Equal((AgentCallLog.Capacity, AgentCallLog.Capacity + 1), (log.Calls.Count, log.Total));
        Assert.Equal(($"call {AgentCallLog.Capacity}", "call 1"), (log.Calls[0].Tool, log.Calls[^1].Tool));
    }
}
