using System.IO;
using System;
using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

public class VoyagePickerTests
{
    private sealed record O(string Name, int Available, double Score, int? Best);

    private static O? Pick(Goal goal, Goal fallback, params O[] options)
        => VoyagePicker.Choose(options, goal, fallback, o => o.Available, o => o.Score, o => o.Best);

    [Fact]
    public void Missing_fish_first_most_available()
    {
        var pick = Pick(Goal.MissingFish, Goal.Points, new O("a", 0, 9000, null), new O("b", 2, 2, 5000), new O("c", 3, 3, 20000));
        Assert.Equal("c", pick!.Name);
    }

    [Fact]
    public void Nothing_available_falling_back_to_points_takes_the_lowest_record()
    {
        Assert.Equal("low", Pick(Goal.MissingFish, Goal.Points, new O("high", 0, 9000, 20000), new O("low", 0, 4000, 9000))!.Name);
        // A route never recorded counts lowest: one is recorded for it.
        Assert.Equal("new", Pick(Goal.MissingFish, Goal.Points, new O("low", 0, 9000, 5000), new O("new", 0, 1000, null))!.Name);
        // Both unrecorded: the better score.
        Assert.Equal("b", Pick(Goal.MissingFish, Goal.Points, new O("a", 0, 1000, null), new O("b", 0, 2000, null))!.Name);
    }

    [Fact]
    public void Leveling_fallback_and_points_goal_go_by_score()
    {
        Assert.Equal("high", Pick(Goal.MissingFish, Goal.Leveling, new O("high", 0, 9000, 1000), new O("low", 0, 4000, null))!.Name);
        Assert.Equal("high", Pick(Goal.Points, Goal.Points, new O("high", 0, 9000, 30000), new O("low", 0, 4000, null))!.Name);
        Assert.Null(Pick(Goal.Points, Goal.Points));
    }

    [Fact]
    public void Uncaught_counts_every_time_of_day_and_includes_the_available()
    {
        using var s = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "game-ocean.json"));
        var game = OceanGameSnapshot.Load(s);
        var stonescale = Kit.Id("Stonescale");
        bool Only(uint id) => id != stonescale;   // everything but Stonescale (sunset only) logged
        foreach (var route in game.Routes.Values.Where(r => r.Stops.Any(st => st.SpectralSpotId == 242)))
        {
            Assert.Equal(1, RouteScorer.UncaughtOn(route.Stops, Kit.Db, Only));
            var sunset = route.Stops.Any(st => st.SpectralSpotId == 242 && st.Time == TimeOfDay.Sunset);
            Assert.Equal(sunset ? 1 : 0, RouteScorer.MissingOn(route.Stops, Kit.Db, Only, _ => true));
        }
        foreach (var route in game.Routes.Values)
            Assert.True(RouteScorer.UncaughtOn(route.Stops, Kit.Db, id => id % 2 == 0) >= RouteScorer.MissingOn(route.Stops, Kit.Db, id => id % 2 == 0));
    }
}
