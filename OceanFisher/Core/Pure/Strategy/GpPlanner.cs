using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>GP management: Thaliak's Favor, cordials, and the GP reserve kept for a Triple Hook in a spectral current.</summary>
internal static class GpPlanner
{
    /// <summary>Is Triple Hook a plausible tool in this zone (enabled, unlocked)? Used for the reserve.</summary>
    private static bool TripleHookExpected(FishingSnapshot s, StrategySettings st) =>
        st.UseTripleHook && s.UsableActions.Contains(FishingIds.TripleHook);

    /// <summary>
    /// GP that must stay untouched when not in a spectral current so that a Triple Hook is affordable once one
    /// starts. Zero in a spectral current, when Triple Hook is off, when under 60 s are left, or when the stop has had
    /// its current (one at most per stop): no current can follow.
    /// </summary>
    public static int Reserve(FishingSnapshot s, StrategySettings st)
    {
        if (s.Spectral || s.IdenticalCastActive || s.SpectralDoneThisStop) return 0;
        if (!TripleHookExpected(s, st)) return 0;
        if (s.SecondsLeftInZone < 60) return 0;
        return FishingIds.TripleHookGp;
    }

    /// <summary>
    /// Triple Hook: in a spectral current or under Identical Cast; outside them only once no current can come at this
    /// stop (it has had its own, or under a minute is left), and only when the next stop still starts with the GP for a
    /// Triple Hook (none after the last stop: GP left there is wasted).
    /// </summary>
    public static bool CanTripleHook(FishingSnapshot s, StrategySettings st) =>
        st.UseTripleHook && s.Gp >= FishingIds.TripleHookGp && s.UsableActions.Contains(FishingIds.TripleHook) &&
        (s.Spectral || s.IdenticalCastActive || NoCurrentLeft(s) && GpAtNextStop(s, FishingIds.TripleHookGp) >= FishingIds.TripleHookGp);

    /// <summary>Outside a spectral current with none to come at this stop: it has had its one, or under a minute is left.</summary>
    public static bool NoCurrentLeft(FishingSnapshot s) =>
        !s.Spectral && !s.IdenticalCastActive && (s.SpectralDoneThisStop || s.SecondsLeftInZone < 60);

    /// <summary>Seconds between the end of a stop and the start of the next (45 s in the logs).</summary>
    public const double SecondsBetweenStops = 45;

    /// <summary>
    /// GP held when the next stop starts, after spending <paramref name="spend"/> now: what regenerates over the rest of
    /// this stop and the sail there, up to the maximum. <see cref="int.MaxValue"/> on the last stop (no next stop).
    /// </summary>
    public static double GpAtNextStop(FishingSnapshot s, int spend) =>
        s.LaterStops.Count == 0
            ? int.MaxValue
            : Math.Min(s.MaxGp, s.Gp - spend + FishingIds.GpRegenPerSecond * (Math.Max(0, s.SecondsLeftInZone) + SecondsBetweenStops));

    /// <summary>GP that Thaliak's Favor can still give from the Angler's Art held now (150 for every 3 stacks).</summary>
    public static int ThaliakGp(FishingSnapshot s, StrategySettings st) =>
        st.UseThaliaksFavor && s.UsableActions.Contains(FishingIds.ThaliaksFavor) ? s.AnglersArtStacks / 3 * FishingIds.ThaliaksFavorGp : 0;

    /// <summary>
    /// GP the cordial <see cref="Upkeep"/> would drink restores: 0 when Cordials are off in the settings, or none in the
    /// bags can be drunk now (a cordial is in UsableActions only when the game would use it: in the bags and off its
    /// recast). Hi-Cordial 400, Cordial 300 (HQ 350), Watered Cordial 150 (HQ 200).
    /// </summary>
    public static int CordialGp(FishingSnapshot s, StrategySettings st)
    {
        if (!st.UseCordials || PickCordial(s, st) is not { } id) return 0;
        var hq = id >= FishingIds.HqOffset;
        return (hq ? id - FishingIds.HqOffset : id) switch
        {
            12669 => 400,
            6141 => hq ? 350 : 300,
            16911 => hq ? 200 : 150,
            _ => 0,
        };
    }

    /// <summary>GP that can be put back within a few seconds: Thaliak's Favor from the stacks held, and a cordial (each as the settings allow).</summary>
    public static int RestorableGp(FishingSnapshot s, StrategySettings st) => ThaliakGp(s, st) + CordialGp(s, st);

    /// <summary>Chum can be used now (enabled, unlocked) with the GP for it and <paramref name="keepGp"/> left over.</summary>
    public static bool ChumUsable(FishingSnapshot s, StrategySettings st, int keepGp) =>
        st.UseChum && s.UsableActions.Contains(FishingIds.Chum) && s.Gp >= FishingIds.ChumGp + keepGp;

    /// <summary>Share of bites (with the planned bait) a caught fish needs before Surface Slap is worth its 200 GP.</summary>
    private const double SurfaceSlapMinShare = 0.08;

    /// <summary>
    /// The fish Surface Slap is planned for while going for <paramref name="target"/> along <paramref name="path"/> with
    /// intuition up, with its share of bites (null: none): the last catch, when the game can slap it, it isn't the target
    /// or a step towards it, and it takes enough of the bait's bites. GP is not looked at here.
    /// </summary>
    public static (FishInfo Fish, double Share)? SlapTarget(IFishData data, BaitEvaluator ev, FishingSnapshot s, EvalContext c,
        FishInfo target, CatchPath path)
    {
        if (!s.IntuitionActive || path.First.IsMooch) return null;
        if (!s.CanSurfaceSlap || s.SurfaceSlapActive || !s.UsableActions.Contains(FishingIds.SurfaceSlap)) return null;
        if (s.LastCatch is not { } l || data.Fish(FishingIds.Norm(l)) is not { } last || last.ItemId == target.ItemId) return null;
        // Never the fish a mooch chain to the target needs (a Snapping Koban that couldn't be mooched, for Glass Dragon).
        if (path.Steps.Any(x => x.Catch.ItemId == last.ItemId)) return null;
        // Its share of the bait's bites leaving the intuition fish out (the intuition boost would hide how often it bites).
        var p = ev.P(c with { IntuitionActive = false, IntuitionEarnedBy = null }, path.First.BaitOrFishId, last);
        return p < SurfaceSlapMinShare ? null : (last, p);
    }

    /// <summary>
    /// GP Chum must leave for a Surface Slap: 200 only while one is planned (<see cref="SlapTarget"/>) and its GP can
    /// still be had before the intuition ends, else none. The one rule for Chum, the chase's timing and the let-go: they
    /// asked 300 GP for Chum with nothing to slap, and switched to points bait (Sothis, 20:11 of 2026-12-22: about 140 GP).
    /// </summary>
    public static int SlapReserve(IFishData data, BaitEvaluator ev, StrategySettings st, FishingSnapshot s, EvalContext c,
        FishInfo target, CatchPath path) =>
        SlapTarget(data, ev, s, c, target, path) != null &&
        s.Gp + RestorableGp(s, st) + FishingIds.GpRegenPerSecond * s.IntuitionSecondsLeft >= FishingIds.SurfaceSlapGp
            ? FishingIds.SurfaceSlapGp : 0;

    /// <summary>
    /// Double Hook: 400 GP, leaving the <see cref="Reserve"/> for a current still to come, counting what Thaliak's Favor
    /// and a cordial can put back at once (14:00 voyage of 2026-12-16: the fugu mission ended one short after six
    /// single hooks at 1032 GP, with a cordial and Angler's Art at hand, because 632 was under the 700 kept).
    /// </summary>
    public static bool CanDoubleHook(FishingSnapshot s, StrategySettings st) =>
        st.UseDoubleHook && s.Gp >= FishingIds.DoubleHookGp && s.Gp - FishingIds.DoubleHookGp + RestorableGp(s, st) >= Reserve(s, st) &&
        s.UsableActions.Contains(FishingIds.DoubleHook);

    /// <summary>First preferred cordial we hold and may use: HQ (id + 1 000 000) before NQ, in <see cref="StrategySettings.CordialIds"/> order.</summary>
    public static uint? PickCordial(FishingSnapshot s, StrategySettings st)
    {
        foreach (var id in st.CordialIds)
        {
            var hq = id + FishingIds.HqOffset;
            if (Has(s, hq) && s.UsableActions.Contains(hq)) return hq;
            if (Has(s, id) && s.UsableActions.Contains(id)) return id;
        }
        return null;
    }

    private static bool Has(FishingSnapshot s, uint id) => s.Inventory.TryGetValue(id, out var n) && n > 0;

    /// <summary>Thaliak's Favor first, then a cordial; null when no GP upkeep is needed.</summary>
    /// <param name="keepStacks">Angler's Art to leave untouched (for Makeshift Bait): Thaliak's only spends what is above it.</param>
    public static FishingAction? Upkeep(FishingSnapshot s, StrategySettings st, int keepStacks = 0)
    {
        if (st.UseThaliaksFavor && s.AnglersArtStacks - 3 >= keepStacks && s.AnglersArtStacks >= 3 && s.Gp <= s.MaxGp - 150 &&
            s.UsableActions.Contains(FishingIds.ThaliaksFavor))
            return new UseFishingAction(FishingIds.ThaliaksFavor,
                $"Thaliak's Favor: {s.AnglersArtStacks} stacks, GP {s.Gp}/{s.MaxGp}");

        if (st.UseCordials)
        {
            var lowGp = s.Gp <= s.MaxGp - 400;
            var spectralNeed = s.Spectral && s.Gp < FishingIds.TripleHookGp && s.Gp <= s.MaxGp - 150;
            if ((lowGp || spectralNeed) && PickCordial(s, st) is { } c)
                return new UseItem(c, lowGp
                    ? $"Cordial: GP {s.Gp}/{s.MaxGp}"
                    : $"Cordial: GP {s.Gp} is under {FishingIds.TripleHookGp} in a spectral current");
        }
        return null;
    }
}
