using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OceanFisher.Core.Pure;

namespace OceanFisher.Tests.Strategy;

/// <summary>Real data + a small snapshot builder for the strategy tests.</summary>
internal static class Kit
{
    public const uint Ragworm = 29714, Krill = 29715, Plump = 29716, Lure = 29717, Glowworm = 2603;
    public const uint DoubleHook = 269, TripleHook = 27523, IdenticalCast = 4596, Thaliak = 26804, Mooch = 297, MoochII = 268,
        Makeshift = 26805;

    private static readonly Lazy<FishDatabase> db = new(() =>
    {
        using var s = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "ocean-fish.json"));
        return FishDatabase.Load(s);
    });

    public static FishDatabase Db => db.Value;

    public static StrategyEngine Engine(StrategySettings? st = null) => new(Db, st);

    public static uint Id(string name) => Db.AllFish.First(f => f.Name == name).ItemId;

    public static StopInfo Stop(uint main, uint spectral, TimeOfDay t) => new(0, 0, main, spectral, t, "Test");
}

internal sealed class Snap
{
    public Goal Goal = Goal.Points;
    public uint Main = 237, Spectral = 238;
    public TimeOfDay Time = TimeOfDay.Sunset;
    public bool InSpectral;
    public uint Weather = 1;
    public float ZoneLeft = 300, SpectralLeft;
    public int Gp = 950, MaxGp = 1000, Level = 100;   // not full: Chum goes on before casts at full GP
    public Dictionary<uint, int> Inventory = new()
    {
        [Kit.Ragworm] = 50, [Kit.Krill] = 50, [Kit.Plump] = 50, [Kit.Lure] = 10, [Kit.Glowworm] = 10,
    };
    public uint CurrentBait;
    public bool Intuition;
    public float IntuitionLeft;
    public Dictionary<uint, int> Caught = new();
    public Dictionary<uint, int>? EarnedBy;
    public uint? Last;
    public bool CanMooch, CanMooch2, CanIdentical, IdenticalActive, CanSlap, Slapped;
    /// <summary>Mooch II unlocked and off its 3-minute recast (the game's CanMooch2 flag ignores the recast).</summary>
    public bool MoochIIReady = true;
    public bool MakeshiftActive;
    public bool? LastLarge;
    public bool LastUnderMakeshift, SpectralDone, ChumActive, PrizeActive;
    public int Stacks;
    /// <summary>The cordials in the bags are on their recast (the game won't use them yet).</summary>
    public bool CordialRecast;
    public Dictionary<uint, int>? EndedCurrent;
    public HashSet<uint> Logged = new();
    public List<Mission> Missions = new();

    public Snap Spectralize(float left = 110) { InSpectral = true; SpectralLeft = left; return this; }
    public Snap Only(params uint[] baits) { Inventory = baits.ToDictionary(b => b, _ => 20); return this; }
    public Snap With(uint item, int n) { Inventory[item] = n; return this; }
    /// <summary>The Missing goal with every fish in the log but these.</summary>
    public Snap MissingOnly(params string[] names)
    {
        Goal = Goal.MissingFish;
        var missing = names.Select(Kit.Id).ToHashSet();
        foreach (var f in Kit.Db.AllFish) if (!missing.Contains(f.ItemId)) Logged.Add(f.ItemId);
        return this;
    }

    public FishingSnapshot Build()
    {
        var usable = new HashSet<uint> { 289, 296, 299, 37047 };
        // UsableActions = unlocked (level) and off recast, regardless of GP and of the fishing phase: GP gates in the strategy.
        if (Level >= 50) usable.Add(Kit.DoubleHook);
        if (Level >= 90) usable.Add(Kit.TripleHook);
        if (CanIdentical && Level >= 50) usable.Add(Kit.IdenticalCast);
        if (Stacks >= 3) usable.Add(Kit.Thaliak);
        if (Level >= 25) usable.Add(Kit.Mooch);
        if (Level >= 63 && MoochIIReady) usable.Add(Kit.MoochII);
        if (Level >= 48) usable.Add(Kit.Makeshift);
        if (Level >= 71) usable.Add(4595);
        if (Level >= 5) usable.Add(4104);      // Chum
        if (Level >= 81) usable.Add(26806);    // Prize Catch
        foreach (var id in Inventory.Keys.Where(k => !CordialRecast && k is 12669 or 6141 or 16911 or 1012669 or 1006141 or 1016911))
            usable.Add(id);
        var logged = Logged;
        return new FishingSnapshot(Goal, Kit.Stop(Main, Spectral, Time), InSpectral, Weather, ZoneLeft, SpectralLeft,
            Gp, MaxGp, Level, Inventory, CurrentBait, Intuition, IntuitionLeft, Caught, Last, CanMooch, CanMooch2,
            CanIdentical, IdenticalActive, Stacks, usable, Missions, id => logged.Contains(id))
        {
            IntuitionEarnedBy = EarnedBy,
            CaughtInEndedCurrent = EndedCurrent,
            CanSurfaceSlap = CanSlap,
            SurfaceSlapActive = Slapped,
            MakeshiftBaitActive = MakeshiftActive,
            LastCatchLarge = LastLarge,
            LastCatchUnderMakeshift = LastUnderMakeshift,
            SpectralDoneThisStop = SpectralDone,
            ChumActive = ChumActive,
            PrizeCatchActive = PrizeActive,
        };
    }
}
