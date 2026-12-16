using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>
/// Which mooch can take a catch. Mooch uses large-sized fish only; Mooch II (100 GP, 3-minute recast) uses
/// average-sized ones; Makeshift Bait (5 Angler's Art, 145 s) lets Mooch take average-sized fish too, but only those
/// caught on a cast started while it is up. So a fish caught to be mooched is lost about half the time when neither
/// Mooch II nor Makeshift Bait is to hand. Angler's Art comes one stack per large-sized fish landed (each fish of a
/// multi-hook), so stacks for Makeshift Bait can't be counted on mid-chase.
/// </summary>
internal static class MoochPlanner
{
    /// <summary>
    /// Share of moochable catches that come out large-sized. From the voyage logs of 2026-12-12: Mooch went through
    /// on 8 of 15 such catches (the game refused it on the other 7, all taken by Mooch II when it was ready).
    /// </summary>
    public const double LargeChance = 0.5;

    /// <summary>Mooch II can be used now: unlocked, off its recast, and the GP for it.</summary>
    public static bool MoochIIReady(FishingSnapshot s) =>
        s.UsableActions.Contains(FishingIds.MoochII) && s.Gp >= FishingIds.MoochIIGp;

    /// <summary>
    /// The last catch can be mooched right now: Mooch takes it (large-sized, or Makeshift Bait was up), or Mooch II
    /// does (average-sized) and is ready. The game's Mooch II flag ignores its recast, so that is checked here.
    /// </summary>
    public static bool CanMoochLast(FishingSnapshot s) =>
        s.LastCatch != null && !s.IdenticalCastActive && (MoochTakesLast(s) || s.CanMooch2 && MoochIIReady(s));

    /// <summary>
    /// Plain Mooch will take the last catch: the game's flag, unless the catch is known to be average-sized and its
    /// cast can't have been under Makeshift Bait (the flag was once seen set for a catch Mooch then refused).
    /// </summary>
    public static bool MoochTakesLast(FishingSnapshot s) =>
        s.CanMooch && (s.LastCatchLarge != false || s.LastCatchUnderMakeshift);

    /// <summary>Makeshift Bait can be used now (enabled, unlocked, 5 stacks).</summary>
    public static bool MakeshiftUsable(FishingSnapshot s, StrategySettings st) =>
        st.UseMakeshiftBait && s.UsableActions.Contains(FishingIds.MakeshiftBait) &&
        s.AnglersArtStacks >= FishingIds.MakeshiftBaitStacks;

    /// <summary>
    /// Prize Catch can be used now (enabled, unlocked, off recast) with the GP for it and <paramref name="keepGp"/> left
    /// over. It makes the next fish hooked large-sized, so plain Mooch takes it.
    /// </summary>
    public static bool PrizeCatchUsable(FishingSnapshot s, StrategySettings st, int keepGp = 0) =>
        st.UsePrizeCatch && s.UsableActions.Contains(FishingIds.PrizeCatch) && s.Gp >= FishingIds.PrizeCatchGp + keepGp;

    /// <summary>
    /// Chance that a fish caught in order to mooch it can then be mooched: certain with Makeshift Bait or Prize Catch
    /// up or to hand (plans use them), or with Mooch II ready; otherwise only a large-sized catch will do.
    /// </summary>
    public static double MoochableChance(FishingSnapshot s, StrategySettings st) =>
        s.MakeshiftBaitActive || s.PrizeCatchActive || MakeshiftUsable(s, st) || MoochIIReady(s) ||
        PrizeCatchUsable(s, st, GpPlanner.Reserve(s, st)) ? 1 : LargeChance;

    /// <summary>
    /// A plan whose next cast catches a fish to mooch, where an average-sized catch couldn't be mooched without
    /// Makeshift Bait (or Prize Catch): Mooch II isn't ready, or the chain has more mooches than its one use per
    /// 3 minutes covers. Not with Prize Catch already up: the catch will be large-sized.
    /// </summary>
    public static bool PlanNeedsMakeshift(FishingSnapshot s, CatchPath path)
    {
        if (s.PrizeCatchActive) return false;
        if (path.Steps.Count < 2 || path.First.IsMooch || !path.Steps[1].IsMooch) return false;
        var mooches = path.Steps.Count(x => x.IsMooch);
        return !MoochIIReady(s) || mooches >= 2;
    }

    /// <summary>
    /// The plan is expected to land its first catch (the fish to mooch) before it is given up: a chase is dropped once
    /// it no longer fits the time left with <see cref="TargetPlanner.SafetyFactor"/>'s margin (a missing fish's long
    /// shot, kept past it, as a missing-fish plan), an intuition chase
    /// when the intuition ends, and a missing-fish plan only when its fish can no longer bite. Makeshift Bait spent on a plan dropped a few casts later is wasted (2026-12-13: used
    /// with 19 s of slack for a Ghoul Barracuda expected in about a minute, chase dropped 28 s later).
    /// </summary>
    public static bool PlanOutlastsFirstCatch(FishingSnapshot s, TargetPlan plan)
    {
        var first = plan.First.Seconds;
        if (s.IntuitionActive) return s.IntuitionSecondsLeft >= first;
        var budget = s.Spectral ? s.SecondsLeftInSpectral : s.SecondsLeftInZone;
        // A missing-fish plan isn't given up for time: it lasts while the fish can bite (this stop, or this current).
        // It only needs the fish to mooch, then one cast of each step after it (Roguesaurus in a 2-minute current,
        // 14:00 voyage of 2026-12-13: an average Hi-aetherlouse went unmooched with Makeshift Bait to hand).
        var firstMooched = budget >= first + plan.Path.Steps.Skip(1).Sum(x => x.Cycle);
        if (!plan.Chase) return firstMooched;
        // A chase past the margin is only kept as a long shot for a missing fish, until it can't land: likewise
        // (16:00 voyage of 2026-12-16: a Coral Manta chase with 81 s of current left kept casting for Hi-aetherlouse,
        // but two average-sized ones went unmooched with Mooch II recharging and GP full for Prize Catch).
        if (plan.TotalSeconds * TargetPlanner.SafetyFactor > budget) return firstMooched;
        return budget - plan.TotalSeconds * TargetPlanner.SafetyFactor >= first;
    }

    /// <summary>The plan wants Makeshift Bait now: its next catch is to be mooched, and the plan lasts until then.</summary>
    public static bool PlanWantsMakeshift(FishingSnapshot s, TargetPlan plan) =>
        PlanNeedsMakeshift(s, plan.Path) && PlanOutlastsFirstCatch(s, plan);

    /// <summary>
    /// Angler's Art Thaliak's Favor must leave for Makeshift Bait: 5 while a plan needs it, unless Mooch II is only
    /// short of GP for a single mooch (Thaliak's Favor's 150 GP then pays for Mooch II, the cheaper way). Whether the
    /// plan will last isn't asked here: short of stacks it is planned as slower than it will be once Makeshift Bait is
    /// up, and holding Thaliak's Favor back costs little.
    /// </summary>
    public static int KeepStacks(FishingSnapshot s, StrategySettings st, TargetPlan plan)
    {
        if (!st.UseMakeshiftBait || !s.UsableActions.Contains(FishingIds.MakeshiftBait) || s.MakeshiftBaitActive) return 0;
        if (!PlanNeedsMakeshift(s, plan.Path)) return 0;
        var path = plan.Path;
        var onlyGp = s.UsableActions.Contains(FishingIds.MoochII) && path.Steps.Count(x => x.IsMooch) < 2;
        return onlyGp ? 0 : FishingIds.MakeshiftBaitStacks;
    }
}
