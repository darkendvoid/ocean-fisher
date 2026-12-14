using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

public class FishPointsTests
{
    [Theory]
    // 02:00 voyage of 2026-12-14 (the game's totals, our catches): learned as 600, 200, 140 and 126 before.
    [InlineData(600, 1, 1, 1, 300)]   // Junior Jinbei, one large
    [InlineData(800, 2, 2, 2, 200)]   // Red Boarfish, a large Double Hook
    [InlineData(560, 4, 4, 4, 70)]    // Guzel Gwl, four large (a large Double Hook among them)
    [InlineData(252, 2, 2, 1, 84)]    // Bright Red Coral, one of two large
    [InlineData(675, 8, 8, 1, 75)]    // Great Red Mantis, one of eight large
    public void Points_per_fish_count_large_ones_twice(long total, int game, int ours, int large, int expected) =>
        Assert.Equal(expected, FishPoints.PerFish(total, game, ours, large));

    [Fact]
    public void Nothing_is_learned_when_our_catches_dont_match_the_games()
    {
        Assert.Null(FishPoints.PerFish(600, 2, 1, 1));  // a catch we didn't see: its size is unknown
        Assert.Null(FishPoints.PerFish(0, 1, 1, 0));
    }
}
