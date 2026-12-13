using System;
using System.IO;
using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

public class RouteScorerTests
{
    private static OceanGameSnapshot Game()
    {
        using var s = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "game-ocean.json"));
        return OceanGameSnapshot.Load(s);
    }

    private static Voyage V(RouteInfo r) => new(0, r);

    [Fact]
    public void Missing_fish_score_counts_uncaught_fish_of_the_route()
    {
        var game = Game();
        foreach (var route in game.Routes.Values.Where(r => r.PrerequisiteQuest == 0))
        {
            var all = RouteScorer.Score(Goal.MissingFish, V(route), Kit.Db, _ => false);
            var none = RouteScorer.Score(Goal.MissingFish, V(route), Kit.Db, _ => true);
            Assert.True(all > 10, route.Name);
            Assert.Equal(0, none);
            var some = RouteScorer.Score(Goal.MissingFish, V(route), Kit.Db, id => id % 2 == 0);
            Assert.InRange(some, 1, all - 1);
        }
    }

    [Fact]
    public void Missing_fish_score_respects_time_of_day_and_reachable_baits()
    {
        var route = Game().Routes.Values.First(r => r.PrerequisiteQuest == 0);
        var withGlow = RouteScorer.Score(Goal.MissingFish, V(route), Kit.Db, _ => false, hasBait: _ => true);
        var oceanOnly = RouteScorer.Score(Goal.MissingFish, V(route), Kit.Db, _ => false, hasBait: FishingIds.IsOceanBait);
        Assert.True(withGlow >= oceanOnly);

        // A route with a Night stop at Galadion has Sothis only with Glowworm (needs the two intuition fish too).
        var sothis = Kit.Id("Sothis");
        var night = Game().Routes.Values.First(r => r.Stops.Any(s => s.Time == TimeOfDay.Night && s.SpectralSpotId == 238));
        var day = Game().Routes.Values.First(r => r.PrerequisiteQuest == 0 && r.Stops.All(s => s.SpectralSpotId != 238 || s.Time != TimeOfDay.Night)
                                                    && r.Stops.Any(s => s.SpectralSpotId == 238));
        bool Only(uint id) => id != sothis;   // everything but Sothis logged
        Assert.Equal(1, RouteScorer.Score(Goal.MissingFish, V(night), Kit.Db, Only, hasBait: _ => true));
        Assert.Equal(0, RouteScorer.Score(Goal.MissingFish, V(night), Kit.Db, Only, hasBait: FishingIds.IsOceanBait));
        Assert.Equal(0, RouteScorer.Score(Goal.MissingFish, V(day), Kit.Db, Only, hasBait: _ => true));
    }

    [Fact]
    public void Missing_count_per_stop_matches_the_route_score()
    {
        foreach (var route in Game().Routes.Values.Where(r => r.PrerequisiteQuest == 0))
        {
            bool Caught(uint id) => id % 3 == 0;
            Assert.Equal(RouteScorer.Score(Goal.MissingFish, V(route), Kit.Db, Caught),
                RouteScorer.MissingOn(route.Stops, Kit.Db, Caught));
            Assert.All(route.Stops, s => Assert.Equal(0, RouteScorer.MissingOn(new[] { s }, Kit.Db, _ => true)));
        }
    }

    [Theory]
    [InlineData(100, Goal.Points)]
    [InlineData(99, Goal.Leveling)]
    [InlineData(60, Goal.Leveling)]
    [InlineData(0, Goal.Points)]   // level unknown: treated as the cap
    public void Missing_goal_with_nothing_missing_falls_back_on_points_at_the_cap_and_experience_below(int level, Goal expected)
    {
        Assert.Equal(expected, GoalFallback.For(Goal.MissingFish, 0, level));
        Assert.Equal(Goal.MissingFish, GoalFallback.For(Goal.MissingFish, 2, level));
        Assert.Equal(Goal.Points, GoalFallback.For(Goal.Points, 0, level));
        Assert.Equal(Goal.Leveling, GoalFallback.For(Goal.Leveling, 0, level));
    }

    [Fact]
    public void Points_score_is_positive_and_blue_fish_add_a_bonus()
    {
        var game = Game();
        var routes = game.Routes.Values.Where(r => r.PrerequisiteQuest == 0).ToList();
        foreach (var r in routes)
        {
            var p = RouteScorer.Score(Goal.Points, V(r), Kit.Db, _ => false);
            Assert.True(p > 0, r.Name);
            var l = RouteScorer.Score(Goal.Leveling, V(r), Kit.Db, _ => false);
            Assert.True(l > p, "leveling adds a per-fish value");
        }
        var night = routes.First(r => r.Stops.Any(s => s.Time == TimeOfDay.Night && s.SpectralSpotId == 238));
        var with = RouteScorer.Score(Goal.Points, V(night), Kit.Db, _ => false);
        var without = RouteScorer.Score(Goal.Points, V(night), Kit.Db, _ => false,
            settings: new StrategySettings { ChaseBlueFishInPointsMode = false });
        Assert.True(with >= without + RouteScorer.BlueFishBonus);
    }

    [Fact]
    public void Routes_with_an_unfinished_prerequisite_quest_are_skipped()
    {
        var game = Game();
        var ruby = game.Routes.Values.First(r => r.PrerequisiteQuest != 0);
        Assert.True(RouteScorer.Score(Goal.Points, V(ruby), Kit.Db, _ => false) > 0);
        Assert.Equal(0, RouteScorer.Score(Goal.Points, V(ruby), Kit.Db, _ => false, canFishRoute: q => q != ruby.PrerequisiteQuest));
        Assert.Equal(0, RouteScorer.Score(Goal.MissingFish, V(ruby), Kit.Db, _ => false, canFishRoute: _ => false));
        Assert.False(RouteScorer.Eligible(V(ruby), _ => false));
        Assert.True(RouteScorer.Eligible(V(ruby), _ => true));
    }
}
