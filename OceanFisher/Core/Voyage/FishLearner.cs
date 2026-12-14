using System;
using System.Collections.Generic;
using OceanFisher.Core.Game;
using OceanFisher.Core.Pure;

namespace OceanFisher.Core.Voyages;

/// <summary>
/// Learns what the data doesn't know (the Thavnairian coast has no points or Double / Triple Hook yields): at the
/// end of each zone it reads the points per fish the game awarded, and from each Double / Triple Hook catch the
/// number landed, stores them in the configuration and feeds them into <see cref="FishDatabase"/>. Only fish whose
/// points were estimates are learned, so the published values are never overwritten by one voyage's numbers.
/// Game thread only.
/// </summary>
public sealed class FishLearner : IDisposable
{
    private readonly Configuration config;
    private readonly FishDatabase db;
    private readonly OceanState ocean;
    private readonly FishingHooks hooks;
    private readonly Action<LogLevel, string> log;
    private readonly HashSet<uint> estimated = new();
    /// <summary>The data's own yields (the prior), by item id: (Double Hook, Triple Hook).</summary>
    private readonly Dictionary<uint, (int Double, int Triple)> priors = new();

    /// <summary>A learned yield replaces the data's only after this many observed Double / Triple Hook catches.</summary>
    public const int MinYieldSamples = 3;
    /// <summary>What we saw land this voyage, by item id: fish landed, and how many of them large-sized.</summary>
    private readonly Dictionary<uint, (int Landed, int Large)> zoneCatches = new();
    private HookKind lastHook = HookKind.Hook;
    private DateTime lastHookAt = DateTime.MinValue;

    public FishLearner(Configuration config, FishDatabase db, OceanState ocean, FishingHooks hooks, Action<LogLevel, string> log)
    {
        this.config = config;
        this.db = db;
        this.ocean = ocean;
        this.hooks = hooks;
        this.log = log;
        foreach (var f in db.AllFish)
            if (!f.PointsKnown) estimated.Add(f.ItemId);
        foreach (var f in db.AllFish)
            if (!f.PointsKnown) priors[f.ItemId] = (f.DoubleHookYield, f.TripleHookYield);
        // Before version 2 the points were the game's total over the fish landed, large-sized ones (worth double)
        // counted once: too high. They are relearned in play (the data's estimates stand in meanwhile).
        if (config.Version < 2)
        {
            foreach (var e in config.LearnedFish.Values) e.Points = 0;
            config.Version = 2;
            config.Save();
        }
        foreach (var (item, e) in config.LearnedFish)
            Apply(item, e);
        hooks.Caught += OnCaught;
    }

    /// <summary>The fish's points were never published (an estimate until learned in play).</summary>
    public bool WasEstimated(uint itemId) => estimated.Contains(itemId);

    public void Dispose() => hooks.Caught -= OnCaught;

    /// <summary>Remember which hook the executor just used (a catch that follows is its yield).</summary>
    public void NoteHook(HookKind kind)
    {
        lastHook = kind;
        lastHookAt = DateTime.Now;
    }

    private void OnCaught(uint itemId, int amount, bool isLarge)
    {
        try
        {
            if (amount < 1) return;
            var seen = zoneCatches.GetValueOrDefault(itemId);
            zoneCatches[itemId] = (seen.Landed + amount, seen.Large + (isLarge ? amount : 0));
            if (!estimated.Contains(itemId)) return;
            var kind = lastHook;
            lastHook = HookKind.Hook;   // one hook, one observation
            if (kind is not (HookKind.DoubleHook or HookKind.TripleHook)) return;
            if (DateTime.Now - lastHookAt > TimeSpan.FromSeconds(20)) return;
            var entry = Entry(itemId);
            if (kind == HookKind.DoubleHook)
            {
                entry.DoubleSum += amount;
                entry.DoubleCount++;
            }
            else
            {
                entry.TripleSum += amount;
                entry.TripleCount++;
            }
            entry.Samples++;
            Apply(itemId, entry);
            config.Save();
        }
        catch (Exception ex)
        {
            log(LogLevel.Warning, $"Learning a catch failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Call when a stop begins. The catches are counted over the voyage (cleared at its first stop): the game's totals
    /// are then matched whether it keeps them per stop or per voyage; a fish counted differently is just not learned.
    /// </summary>
    public void OnZoneStart(int zone)
    {
        if (zone == 0) zoneCatches.Clear();
    }

    /// <summary>Call when a zone ends: stores the points per fish the game gave for fish the data had no points for.</summary>
    public void OnZoneEnd()
    {
        var changed = false;
        foreach (var lp in ocean.LearnedPoints())
        {
            if (!estimated.Contains(lp.ItemId)) continue;
            var name = db.Fish(lp.ItemId)?.Name ?? $"item {lp.ItemId}";
            var seen = zoneCatches.GetValueOrDefault(lp.ItemId);
            if (FishPoints.PerFish(lp.Total, lp.Landed, seen.Landed, seen.Large) is not { } points)
            {
                DebugLog.Write("Not learning {Fish}'s points: the game counts {Game} landed, we saw {Ours} ({Large} large)",
                    name, lp.Landed, seen.Landed, seen.Large);
                continue;
            }
            var entry = Entry(lp.ItemId);
            if (entry.Points == points) continue;
            entry.Points = points;
            entry.Samples++;
            Apply(lp.ItemId, entry);
            changed = true;
            log(LogLevel.Info, $"Learned: {name} is worth {points} points ({lp.Total} for {seen.Landed}, {seen.Large} of them large).");
        }
        if (changed) config.Save();
    }

    private LearnedFishEntry Entry(uint itemId)
    {
        if (!config.LearnedFish.TryGetValue(itemId, out var e))
            config.LearnedFish[itemId] = e = new LearnedFishEntry();
        return e;
    }

    /// <summary>
    /// Feeds the entry into the database. A yield is applied only after <see cref="MinYieldSamples"/> observations,
    /// as the mean of them and the data's own value (counted as two observations), so one lucky hook can't set it.
    /// </summary>
    private void Apply(uint itemId, LearnedFishEntry e)
    {
        var prior = priors.GetValueOrDefault(itemId);
        e.DoubleHookYield = Yield(e.DoubleSum, e.DoubleCount, prior.Double);
        e.TripleHookYield = Yield(e.TripleSum, e.TripleCount, prior.Triple);
        db.ApplyLearned(itemId, e.Points, e.DoubleHookYield, e.TripleHookYield);
    }

    private static int Yield(int sum, int count, int prior)
    {
        if (count < MinYieldSamples) return 0;
        var weight = prior > 0 ? 2 : 0;
        return Math.Max(1, (int)Math.Round((sum + prior * (double)weight) / (count + weight)));
    }
}
