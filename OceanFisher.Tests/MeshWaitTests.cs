using System;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests;

public class MeshWaitTests
{
    private static readonly DateTime T0 = new(2027, 1, 1, 12, 0, 0);
    private static DateTime At(double seconds) => T0.AddSeconds(seconds);
    private static TimeSpan Seconds(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void AWalkIsHeldOnlyWhileDueWithoutAMesh()
    {
        var wait = new MeshWait(Seconds(60));
        wait.Tick(At(0), meshReady: false, walkDue: false);
        Assert.False(wait.Holding); // under way already: left alone
        wait.Tick(At(0.5), meshReady: false, walkDue: true);
        Assert.True(wait.Holding);
        wait.Tick(At(1), meshReady: true, walkDue: true);
        Assert.False(wait.Holding);
    }

    [Fact]
    public void TimeHeldDoesNotCountAgainstTheWalk()
    {
        var wait = new MeshWait(Seconds(60));
        Assert.Equal(TimeSpan.Zero, wait.Tick(At(0), false, true));
        Assert.Equal(Seconds(0.5), wait.Tick(At(0.5), false, true));
        Assert.Equal(Seconds(0.5), wait.Tick(At(1), true, true));
        Assert.Equal(TimeSpan.Zero, wait.Tick(At(1.5), true, false));
    }

    [Fact]
    public void TimeNotTickedNeitherCountsAgainstTheWalkNorMuchTowardsTheLimit()
    {
        var wait = new MeshWait(Seconds(5));
        wait.Tick(At(0), true, false);
        Assert.Equal(Seconds(40), wait.Tick(At(40), false, true)); // a cutscene
        Assert.Equal(Seconds(40), wait.Tick(At(80), false, true));
        Assert.False(wait.Expired);
    }

    [Fact]
    public void TheLimitCoversAllOfARunsWalks()
    {
        var wait = new MeshWait(Seconds(2));
        for (var s = 0.0; s <= 1.5; s += 0.5) wait.Tick(At(s), false, true);
        Assert.False(wait.Expired);
        wait.NewWalk();
        for (var s = 10.0; s <= 11; s += 0.5) wait.Tick(At(s), false, true);
        Assert.True(wait.Expired);
        wait.Reset();
        Assert.False(wait.Expired);
    }

    [Fact]
    public void ALostMeshIsReportedOnce()
    {
        var wait = new MeshWait(Seconds(60));
        wait.Tick(At(0), true, false);
        Assert.False(wait.TakeLost());
        wait.Tick(At(0.5), false, false); // gone for a moment while walking
        wait.Tick(At(1), true, true);
        Assert.True(wait.TakeLost());
        Assert.False(wait.TakeLost());
    }
}
