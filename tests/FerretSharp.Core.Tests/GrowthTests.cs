using FerretSharp.Testing;
using Xunit.Sdk;

namespace FerretSharp.Core.Tests;

public sealed class GrowthTests
{
    /// <summary>The tests that rely on it pass for linear code either way: only this one shows that they can fail.</summary>
    [Fact]
    public void Quadratic_work_is_told_from_linear_work()
    {
        Growth.AssertLinear(2_000_000, n => n, n => Spin(n));

        var error = Assert.Throws<FailException>(() => Growth.AssertLinear(2_000, n => n, n => Spin((long)n * n)));
        Assert.Contains("more than linear", error.Message, StringComparison.Ordinal);
    }

    private static long Spin(long steps)
    {
        var sum = 0L;
        for (var i = 0L; i < steps; i++)
        {
            sum += i ^ (sum << 1);
        }

        return sum;
    }
}
