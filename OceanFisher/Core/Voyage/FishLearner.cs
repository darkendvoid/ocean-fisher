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
    private readonly Dictionary<(uint Item, HookKind Kind), (int Sum, int Count)> yields = new();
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
        foreach (var (item, e) in config.LearnedFish)
            db.ApplyLearned(item, e.Points, e.DoubleHookYield, e.TripleHookYield);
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
            if (!estimated.Contains(itemId) || amount < 1) return;
            if (lastHook is not (HookKind.DoubleHook or HookKind.TripleHook)) return;
            if (DateTime.Now - lastHookAt > TimeSpan.FromSeconds(20)) return;
            var key = (itemId, lastHook);
            var (sum, count) = yields.GetValueOrDefault(key);
            yields[key] = (sum + amount, count + 1);
            var mean = (int)Math.Round(yields[key].Sum / (double)yields[key].Count);
            var entry = Entry(itemId);
            var old = lastHook == HookKind.DoubleHook ? entry.DoubleHookYield : entry.TripleHookYield;
            // Blend with what was saved before, which counts as three observations.
            var blended = old > 0 ? (int)Math.Round((old * 3.0 + yields[key].Sum) / (3 + yields[key].Count)) : mean;
            if (blended == old) return;
            if (lastHook == HookKind.DoubleHook) entry.DoubleHookYield = blended;
            else entry.TripleHookYield = blended;
            entry.Samples++;
            Apply(itemId, entry);
            config.Save();
        }
        catch (Exception ex)
        {
            log(LogLevel.Warning, $"Learning a catch failed: {ex.Message}");
        }
    }

    /// <summary>Call when a zone ends: stores the points per fish the game gave for fish the data had no points for.</summary>
    public void OnZoneEnd()
    {
        var changed = false;
        foreach (var lp in ocean.LearnedPoints())
        {
            if (lp.Points <= 0 || !estimated.Contains(lp.ItemId)) continue;
            var entry = Entry(lp.ItemId);
            if (entry.Points == lp.Points) continue;
            entry.Points = lp.Points;
            entry.Samples++;
            Apply(lp.ItemId, entry);
            changed = true;
            var name = db.Fish(lp.ItemId)?.Name ?? $"item {lp.ItemId}";
            log(LogLevel.Info, $"Learned: {name} is worth {lp.Points} points.");
        }
        if (changed) config.Save();
    }

    private LearnedFishEntry Entry(uint itemId)
    {
        if (!config.LearnedFish.TryGetValue(itemId, out var e))
            config.LearnedFish[itemId] = e = new LearnedFishEntry();
        return e;
    }

    private void Apply(uint itemId, LearnedFishEntry e) => db.ApplyLearned(itemId, e.Points, e.DoubleHookYield, e.TripleHookYield);
}
