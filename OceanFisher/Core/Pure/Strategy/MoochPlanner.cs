using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>
/// Which mooch can take a catch. Mooch uses large-sized fish only; Mooch II (100 GP, 3-minute recast) uses
/// average-sized ones; Makeshift Bait (5 Angler's Art, 145 s) lets Mooch take average-sized fish too, but only those
/// caught on a cast started while it is up. So a fish caught to be mooched is lost about half the time when neither
/// Mooch II nor Makeshift Bait is to hand.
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
        s.LastCatch != null && !s.IdenticalCastActive && (s.CanMooch || s.CanMooch2 && MoochIIReady(s));

    /// <summary>Makeshift Bait can be used now (enabled, unlocked, 5 stacks).</summary>
    public static bool MakeshiftUsable(FishingSnapshot s, StrategySettings st) =>
        st.UseMakeshiftBait && s.UsableActions.Contains(FishingIds.MakeshiftBait) &&
        s.AnglersArtStacks >= FishingIds.MakeshiftBaitStacks;

    /// <summary>
    /// Chance that a fish caught in order to mooch it can then be mooched: certain with Makeshift Bait up or to hand
    /// (plans use it), or with Mooch II ready; otherwise only a large-sized catch will do.
    /// </summary>
    public static double MoochableChance(FishingSnapshot s, StrategySettings st) =>
        s.MakeshiftBaitActive || MakeshiftUsable(s, st) || MoochIIReady(s) ? 1 : LargeChance;

    /// <summary>
    /// A plan whose next cast catches a fish to mooch, where an average-sized catch couldn't be mooched without
    /// Makeshift Bait: Mooch II isn't ready, or the chain has more mooches than its one use per 3 minutes covers.
    /// </summary>
    public static bool PlanNeedsMakeshift(FishingSnapshot s, CatchPath path)
    {
        if (path.Steps.Count < 2 || path.First.IsMooch || !path.Steps[1].IsMooch) return false;
        var mooches = path.Steps.Count(x => x.IsMooch);
        return !MoochIIReady(s) || mooches >= 2;
    }

    /// <summary>
    /// Angler's Art Thaliak's Favor must leave for Makeshift Bait: 5 while a plan needs it, unless Mooch II is only
    /// short of GP for a single mooch (Thaliak's Favor's 150 GP then pays for Mooch II, the cheaper way).
    /// </summary>
    public static int KeepStacks(FishingSnapshot s, StrategySettings st, CatchPath path)
    {
        if (!st.UseMakeshiftBait || !s.UsableActions.Contains(FishingIds.MakeshiftBait) || s.MakeshiftBaitActive) return 0;
        if (!PlanNeedsMakeshift(s, path)) return 0;
        var onlyGp = s.UsableActions.Contains(FishingIds.MoochII) && path.Steps.Count(x => x.IsMooch) < 2;
        return onlyGp ? 0 : FishingIds.MakeshiftBaitStacks;
    }
}
