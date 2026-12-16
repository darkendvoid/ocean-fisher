using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests;

public class ContractsTests
{
    [Fact]
    public void BiteWindow_Contains_respects_bounds_and_slack()
    {
        var w = new BiteWindow(4f, 8f);
        Assert.True(w.Contains(6f, 0f));
        Assert.False(w.Contains(9f, 0f));
        Assert.True(w.Contains(9f, 1.5f));
        Assert.True(new BiteWindow(9f, null).Contains(30f, 0f));
    }

    [Fact]
    public void Routes_sharing_a_name_are_told_apart_by_the_destination_time()
    {
        StopInfo Stop(int i, TimeOfDay t) => new(i, 0, 0, 0, t, "stop");
        var day = new RouteInfo(8, "Bloodbrine Sea", true, new[] { Stop(0, TimeOfDay.Sunset), Stop(1, TimeOfDay.Night), Stop(2, TimeOfDay.Day) }, 0);
        var sunset = new RouteInfo(9, "Bloodbrine Sea", true, new[] { Stop(0, TimeOfDay.Night), Stop(1, TimeOfDay.Day), Stop(2, TimeOfDay.Sunset) }, 0);
        Assert.Equal("Bloodbrine Sea (day)", day.Label);
        Assert.Equal("Bloodbrine Sea (sunset)", sunset.Label);
        Assert.Equal("x", new RouteInfo(1, "x", true, System.Array.Empty<StopInfo>(), 0).Label);
    }
}
