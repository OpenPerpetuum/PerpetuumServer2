using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyConcurrencyLimiterTests
{
    [Fact]
    public void Background_review_cannot_acquire_the_last_interactive_slot()
    {
        var limiter = new SparkyConcurrencyLimiter();

        Assert.False(limiter.TryAcquireBackground(SparkyApiProfile.Dev, profileLimit: 1, globalLimit: 1));
        Assert.True(limiter.TryAcquireBackground(SparkyApiProfile.Dev, profileLimit: 3, globalLimit: 3));
        Assert.True(limiter.TryAcquire(SparkyApiProfile.Dev, profileLimit: 3, globalLimit: 3));
        Assert.True(limiter.TryAcquire(SparkyApiProfile.Dev, profileLimit: 3, globalLimit: 3));
        Assert.False(limiter.TryAcquireBackground(SparkyApiProfile.Dev, profileLimit: 3, globalLimit: 3));
        Assert.False(limiter.TryAcquire(SparkyApiProfile.Dev, profileLimit: 3, globalLimit: 3));

        limiter.Release(SparkyApiProfile.Dev);
        limiter.Release(SparkyApiProfile.Dev);
        limiter.Release(SparkyApiProfile.Dev);
    }

    [Fact]
    public void Background_lease_can_be_released_after_an_exception()
    {
        var limiter = new SparkyConcurrencyLimiter();
        Assert.True(limiter.TryAcquireBackground(SparkyApiProfile.Live, profileLimit: 2, globalLimit: 2));

        try
        {
            throw new InvalidOperationException("simulated analyzer error");
        }
        catch (InvalidOperationException)
        {
            limiter.Release(SparkyApiProfile.Live);
        }

        Assert.True(limiter.TryAcquire(SparkyApiProfile.Live, profileLimit: 2, globalLimit: 2));
        limiter.Release(SparkyApiProfile.Live);
    }
}
