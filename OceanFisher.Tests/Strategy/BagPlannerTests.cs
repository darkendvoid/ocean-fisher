using System.Collections.Generic;
using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

public class BagPlannerTests
{
    // Open Rhotano Sea at sunset: stop 3 of the 18:00 voyage of 2026-12-16 (Rhotano Sea, sunset).
    private static readonly StopInfo Rhotano = new(2, 0, 241, 242, TimeOfDay.Sunset, "Open Rhotano Sea");

    private static uint Id(string name) => Kit.Id(name);

    private static BagStack Stack(int slot, string name, int quantity) => new(0, slot, Id(name), quantity);

    [Fact]
    public void Wanted_counts_the_stops_new_kinds_and_the_casting_slot()
    {
        // 20 kinds between the stop and its current, counted as at most a stop's worth, plus the slot casting needs.
        Assert.Equal(BagPlanner.NewKindsPerStop + 1, BagPlanner.SlotsWanted(Kit.Db, new[] { Rhotano }, new HashSet<uint>()));
        // Kinds already in the bags stack: 20 - 10 = 10 new.
        var spot241 = Kit.Db.FishAt(241).Select(f => f.ItemId).ToHashSet();
        Assert.Equal(10 + 1, BagPlanner.SlotsWanted(Kit.Db, new[] { Rhotano }, spot241));
    }

    [Fact]
    public void Nothing_is_sold_with_room_enough()
    {
        var sellable = new[] { Stack(0, "Ghost Shark", 12) };
        Assert.Empty(BagPlanner.ToSell(15, 15, sellable, new HashSet<uint>(), null));
        Assert.Empty(BagPlanner.ToSell(20, 15, sellable, new HashSet<uint>(), null));
    }

    [Fact]
    public void Sells_what_the_next_stop_cant_refill_first_then_the_smallest()
    {
        var coming = BagPlanner.FishOf(Kit.Db, new[] { Rhotano });
        var sellable = new[]
        {
            Stack(0, "Lampfish", 1),        // stop 3 brings it back: last
            Stack(1, "Ghost Shark", 12),
            Stack(2, "Heavenskey", 4),
            Stack(3, "Little Leviathan", 1),
            Stack(4, "Sunfly", 2),
        };
        var plan = BagPlanner.ToSell(free: 12, wanted: 15, sellable, coming, lastCatch: null);
        Assert.Equal(new[] { "Little Leviathan", "Sunfly", "Heavenskey" }, plan.Select(s => Kit.Db.Fish(s.ItemId)!.Name));

        // Short of more than there is to sell: everything, the stop's own fish last.
        var all = BagPlanner.ToSell(free: 0, wanted: 15, sellable, coming, lastCatch: null);
        Assert.Equal(5, all.Count);
        Assert.Equal("Lampfish", Kit.Db.Fish(all[^1].ItemId)!.Name);
    }

    [Fact]
    public void The_last_catch_is_kept_for_a_mooch()
    {
        var sellable = new[] { Stack(0, "Ghoul Barracuda", 1), Stack(1, "Ghost Shark", 12) };
        var plan = BagPlanner.ToSell(free: 0, wanted: 2, sellable, new HashSet<uint>(), lastCatch: Id("Ghoul Barracuda"));
        Assert.Equal(new[] { "Ghost Shark" }, plan.Select(s => Kit.Db.Fish(s.ItemId)!.Name));
    }

    [Fact]
    public void The_1800_voyage_would_have_made_room_before_stop_3()
    {
        // Stops 1 and 2 landed 20 kinds into 29 free slots: 9 left, and stop 3 landed 10 more (the 10th filled the bags).
        string[] landed =
        [
            "Leopard Eel", "Galadion Goby", "Jasperhead", "Ghost Shark", "Heavenskey", "Merman's Mane", "Fishmonger", "Rosy Bream",
            "La Noscean Jelly", "Ghoul Barracuda", "Momora Mora", "Azeyma's Sleeve", "Shipwreck's Sail", "Mythril Sovereign",
            "Charlatan Survivor", "Sunfly", "Marine Bomb", "Shaggy Seadragon", "Gladius", "Little Leviathan",
        ];
        var inBags = landed.Select(Id).ToHashSet();
        var sellable = landed.Select((n, i) => Stack(i, n, 1 + i % 4)).ToList();
        var wanted = BagPlanner.SlotsWanted(Kit.Db, new[] { Rhotano }, inBags);
        var plan = BagPlanner.ToSell(9, wanted, sellable, BagPlanner.FishOf(Kit.Db, new[] { Rhotano }), Id("Little Leviathan"));
        // Room for stop 3's 10 new kinds and a cast after them.
        Assert.True(9 + plan.Count >= 10 + 1, $"wanted {wanted}, selling {plan.Count}");
        Assert.DoesNotContain(plan, s => s.ItemId == Id("Little Leviathan"));
    }

    [Fact]
    public void Ashore_full_bags_sell_the_smallest_stacks_up_to_room_for_the_desynthesis()
    {
        var sellable = new[]
        {
            Stack(0, "Ghost Shark", 12), Stack(1, "Heavenskey", 4), Stack(2, "Little Leviathan", 1),
            Stack(3, "Sunfly", 2), Stack(4, "Lampfish", 1), Stack(5, "Gladius", 3), Stack(6, "Rosy Bream", 7),
        };
        var plan = BagPlanner.AshorePlan(0, sellable);
        Assert.Equal(BagPlanner.AshoreFree, plan.Count);
        Assert.DoesNotContain(plan, s => s.ItemId == Id("Ghost Shark") || s.ItemId == Id("Rosy Bream"));
        Assert.Empty(BagPlanner.AshorePlan(BagPlanner.AshoreFree, sellable));
        Assert.Equal(2, BagPlanner.AshorePlan(BagPlanner.AshoreFree - 2, sellable).Count);
    }
}
