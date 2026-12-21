using System;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests;

public class LostFishTests
{
    [Theory]
    [InlineData(1117u, true)]
    [InlineData(1119u, true)]
    [InlineData(1120u, true)]
    [InlineData(3515u, true)]
    [InlineData(1116u, false)]   // Something bites!
    [InlineData(1127u, false)]   // Nothing bites.
    [InlineData(3516u, false)]   // The fish sense something amiss.
    public void Only_the_loss_messages_count(uint id, bool loss) => Assert.Equal(loss, LostFish.IsLoss(id));

    [Fact]
    public void One_cast_is_counted_once_and_a_new_stop_starts_over()
    {
        var lost = new LostFish();
        var cast = new DateTime(2026, 12, 20, 18, 0, 0);
        lost.Lost(cast);
        lost.Lost(cast);
        lost.Lost(cast.AddSeconds(20));
        Assert.Equal(2, lost.ThisStop);
        lost.StartStop();
        Assert.Equal(0, lost.ThisStop);
    }
}
