using System;
using System.IO;
using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Data;

public class DataTests
{
    private static Stream Open(string name) => File.OpenRead(Path.Combine(AppContext.BaseDirectory, name));
    private static FishDatabase Db() { using var s = Open("ocean-fish.json"); return FishDatabase.Load(s); }
    private static OceanGameSnapshot Game() { using var s = Open("game-ocean.json"); return OceanGameSnapshot.Load(s); }

    private const string Pattern =
        "BD TD ND RD BS TS NS RS BN TN NN RN TD ND RD BS TS NS RS BN TN NN RN BD ND RD BS TS NS RS BN TN NN RN BD TD RD BS TS NS RS BN TN NN RN BD TD ND BS TS NS RS BN TN NN RN BD TD ND RD TS NS RS BN TN NN RN BD TD ND RD BS NS RS BN TN NN RN BD TD ND RD BS TS RS BN TN NN RN BD TD ND RD BS TS NS BN TN NN RN BD TD ND RD BS TS NS RS TN NN RN BD TD ND RD BS TS NS RS BN NN RN BD TD ND RD BS TS NS RS BN TN RN BD TD ND RD BS TS NS RS BN TN NN";

    [Fact]
    public void Database_loads_all_items_and_spots()
    {
        var db = Db();
        Assert.Equal(259, db.AllFish.Select(f => f.ItemId).Distinct().Count());
        Assert.Equal(26, db.AllFish.Select(f => f.FishingSpotId).Distinct().Count());
        Assert.Equal(10, db.FishAt(237).Count);
        Assert.NotNull(db.Pool(237, 29714));
        Assert.True(db.Pool(237, 29714)!.Catches[28937] > 1000);
        Assert.Empty(db.FishAt(1));
    }

    [Fact]
    public void Pfn_fish_all_have_known_points_and_thavnair_does_not()
    {
        var db = Db();
        var thav = new uint[] { 334, 335, 336, 337 };
        foreach (var f in db.AllFish)
            Assert.Equal(!thav.Contains(f.FishingSpotId), f.PointsKnown);
        Assert.Equal(220, db.AllFish.Count(f => f.PointsKnown));
    }

    [Fact]
    public void Legendary_set_and_special_fish()
    {
        var db = Db();
        var leg = db.AllFish.Where(f => f.Legendary).Select(f => f.Name).Distinct().ToArray();
        Assert.Equal(13, leg.Length);
        Assert.Contains("Sothis", leg);
        Assert.All(db.AllFish.Where(f => f.Legendary), f => Assert.Equal(5, f.Stars));

        var sothis = db.AllFish.Single(f => f.Name == "Sothis");
        Assert.Equal(new[] { 2, 1 }, sothis.Intuition.Select(i => i.Count).ToArray());
        Assert.Equal(new[] { "Heavenskey", "Navigator's Print" },
            sothis.Intuition.Select(i => db.Fish(i.ItemId)!.Name).ToArray());
        Assert.Contains(sothis.Baits, b => b.BaitId == 2603);
        Assert.Equal(15, sothis.IntuitionSeconds);

        var plac = db.AllFish.Single(f => f.Name == "Placodus");
        Assert.True(plac.MoochOnly);
        Assert.Equal("Rothlyt Mussel", db.Fish(plac.Mooches.Single().BaitId)!.Name);
        Assert.Empty(plac.Baits);
    }

    [Fact]
    public void Drunkfish_needs_three_chovy()
    {
        var db = Db();
        var d = db.AllFish.Single(f => f.Name == "Drunkfish");
        Assert.Equal(60, d.IntuitionSeconds);
        var req = Assert.Single(d.Intuition);
        Assert.Equal("Galadion Chovy", db.Fish(req.ItemId)!.Name);
        Assert.Equal(3, req.Count);
        Assert.Equal(Tug.Ferocious, d.Tug);
    }

    [Fact]
    public void ApplyLearned_replaces_estimates()
    {
        var db = Db();
        var f = db.AllFish.First(x => !x.PointsKnown);
        var id = f.ItemId;
        db.ApplyLearned(id, 321, 4, 6);
        var n = db.Fish(id)!;
        Assert.Equal(321, n.Points);
        Assert.True(n.PointsKnown);
        Assert.Equal(4, n.DoubleHookYield);
        Assert.Equal(6, n.TripleHookYield);
        Assert.Contains(db.FishAt(f.FishingSpotId), x => x.ItemId == id && x.Points == 321);
        Assert.Contains(db.AllFish, x => x.ItemId == id && x.Points == 321);
    }

    [Fact]
    public void Bonus_categories_come_from_game_data()
    {
        var db = Db();
        var game = Game();
        foreach (var m in game.Fish.Values)
        {
            var expected = new[] { m.PartyBonus, m.IndividualBonus }.Where(x => x != 0).Distinct().OrderBy(x => x);
            Assert.Equal(expected, db.BonusCategories(m.ItemId).OrderBy(x => x));
        }
    }

    [Fact]
    public void Snapshot_routes_and_table()
    {
        var g = Game();
        Assert.Equal(21, g.Routes.Count);
        Assert.Equal(144, g.RouteTable.Count);
        Assert.All(g.Routes.Where(r => r.Key <= 12), r => Assert.True(r.Value.IndigoLine));
        Assert.All(g.Routes.Where(r => r.Key > 12), r => Assert.False(r.Value.IndigoLine));
        var r1 = g.Routes[1];
        Assert.Equal(3, r1.Stops.Count);
        Assert.Equal(new[] { TimeOfDay.Day, TimeOfDay.Sunset, TimeOfDay.Night }, r1.Stops.Select(s => s.Time).ToArray());
        Assert.Equal(238u, r1.Stops[1].SpectralSpotId);
        Assert.Equal(237u, r1.Stops[1].MainSpotId);
        Assert.Equal("Outer Galadion Bay", r1.Stops[1].Name);
        Assert.Equal(68089u, g.Routes[13].PrerequisiteQuest);
        Assert.Equal(259, g.Fish.Count);
    }

    [Fact]
    public void Mission_parsing()
    {
        var g = Game();
        var weak = g.Missions[4];
        Assert.Equal(MissionKind.Tug, weak.Kind);
        Assert.Equal(Tug.Weak, weak.Tug);
        Assert.Equal(34, weak.Target);
        Assert.Equal(MissionKind.MinStars, g.Missions[2].Kind);
        Assert.Equal(3, g.Missions[2].MinStars);
        Assert.Equal(MissionKind.Unknown, g.Missions[3].Kind);
        Assert.Equal(new uint[] { 15, 21 }, g.Missions[1].Categories.ToArray());
        Assert.Equal(MissionKind.Category, g.Missions[1].Kind);
        Assert.Equal(Tug.Ferocious, g.Missions[6].Tug);
        Assert.Equal(Tug.Strong, g.Missions[5].Tug);
        Assert.Equal(110, g.BonusMultipliers[1]);
    }

    private static char TimeLetter(TimeOfDay t) => t switch { TimeOfDay.Day => 'D', TimeOfDay.Sunset => 'S', _ => 'N' };

    private static string IndigoCode(RouteInfo r)
    {
        var last = r.Stops[2];
        var dest = last.IkdSpotId switch { 3 => 'N', 4 => 'R', 6 => 'B', 7 => 'T', _ => '?' };
        return $"{dest}{TimeLetter(last.Time)}";
    }

    [Fact]
    public void Schedule_reproduces_pfn_pattern_for_30_days()
    {
        var g = Game();
        var pattern = Pattern.Split(' ');
        Assert.Equal(144, pattern.Length);
        var start = 1_700_000_000L - 1_700_000_000L % 7200;
        var slot0 = VoyageSchedule.SlotAt(start);
        for (var i = 0; i < 30 * 12; i++)
        {
            var now = start + i * 7200L + 30;
            Assert.Equal(slot0 + i, VoyageSchedule.SlotAt(now));
            var v = VoyageSchedule.Upcoming(now, 1, true, false, g.Routes, g.RouteTable)[0];
            Assert.Equal(VoyageSchedule.BoardingStart(slot0 + i), v.BoardingStartUnix);
            var idx = (int)((88 + v.BoardingStartUnix / 7200) % 144);
            Assert.Equal(pattern[idx], IndigoCode(v.Route));
        }
    }

    [Fact]
    public void Boarding_window_is_included_then_dropped()
    {
        var g = Game();
        var b = VoyageSchedule.BoardingStart(5000);
        var open = VoyageSchedule.Upcoming(b + 899, 2, true, true, g.Routes, g.RouteTable);
        Assert.Equal(2, open.Count);
        Assert.All(open, v => Assert.Equal(b, v.BoardingStartUnix));
        Assert.True(open[0].Route.IndigoLine);
        Assert.False(open[1].Route.IndigoLine);
        Assert.Equal(b + 900, open[0].BoardingEndUnix);

        var closed = VoyageSchedule.Upcoming(b + 900, 3, true, true, g.Routes, g.RouteTable);
        Assert.Equal(b + 7200, closed[0].BoardingStartUnix);
        Assert.True(closed[0].Route.IndigoLine);
        Assert.False(closed[1].Route.IndigoLine);
        Assert.Equal(b + 14400, closed[2].BoardingStartUnix);

        var second = VoyageSchedule.Upcoming(b, 4, false, true, g.Routes, g.RouteTable);
        Assert.All(second, v => Assert.False(v.Route.IndigoLine));
        Assert.Equal(new[] { b, b + 7200, b + 14400, b + 21600 }, second.Select(v => v.BoardingStartUnix).ToArray());
        Assert.Equal(0, VoyageSchedule.SecondsUntilBoarding(b + 10));
        Assert.Equal(7200 - 1000, VoyageSchedule.SecondsUntilBoarding(b + 1000));
        Assert.Equal(57600, VoyageSchedule.Epoch);
    }
}
