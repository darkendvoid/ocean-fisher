using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>Per-route expected catches that feed the bonus multipliers (see <see cref="BonusPlanner.RouteMultiplier"/>).</summary>
internal sealed class RouteBonusStats
{
    public Dictionary<uint, double> CategoryCatches { get; } = new();
    public double SpectralCatches;
    public double FourStarCatches;
    public bool BlueReachable;
}

/// <summary>
/// The end-of-voyage bonus multipliers a solo player can reach (pf-n "bonuses", IKDContentBonus) and what a single
/// catch is worth towards them: (multiplier - 1) x expected voyage score x how much it raises the chance of reaching
/// the bonus (<see cref="ReachChance"/>). The count bonuses are capped so they never dwarf the fish's own points;
/// missions are not (see <see cref="MissionBonus"/>).
/// </summary>
internal static class BonusPlanner
{
    /// <summary>Assumed voyage score when no progress is known.</summary>
    public const double DefaultVoyageScore = 12000;
    public const double SecondsPerCatch = 16;
    public const double SecondsPerSpectralCatch = 8;
    public const double SecondsPerStop = 300;
    public const double SpectralSecondsPerStop = 110;
    /// <summary>A whole current's fish, multi hooks included (08:00 voyage of 2026-12-21: 16, 16 and about 16).</summary>
    public const double SpectralCatchesPerCurrent = 15;
    /// <summary>Share of the catches to come that an individual category's fish may be, when fished for.</summary>
    public const double CategoryShare = 0.5;

    /// <summary>IKDContentBonus individual categories: id, fish needed, multiplier.</summary>
    public static readonly (uint Category, int Target, double Mult)[] Individual =
    {
        (22, 25, 1.2),   // Sticking it to the Manta
        (42, 50, 1.2),   // Shrimp Smorgasbord
        (56, 50, 1.2),   // Time Waits for No Mantis
    };

    public static readonly (int Target, double Mult)[] SpectralCatchBonuses = { (15, 1.1), (35, 1.2) };
    public const double RareCatchMult = 1.1, LifetimeMult = 1.2;

    /// <summary>Mission bonuses by number of missions done (Amateur, Enthusiast, Fanatic).</summary>
    public static readonly double[] MissionMult = { 1.0, 1.05, 1.1, 1.2 };

    public static double ExpectedScore(VoyageProgress? p) =>
        p == null ? DefaultVoyageScore : Math.Max(DefaultVoyageScore, p.Score + 6000);

    private static double CatchCapacity(EvalContext c) =>
        (c.SecondsLeft + (c.Progress?.StopsAfterThis ?? 1) * SecondsPerStop) / SecondsPerCatch;

    private static double SpectralCapacity(EvalContext c) =>
        ((c.Spectral ? c.SecondsLeft : 0) + (c.Progress?.StopsAfterThis ?? 1) * SpectralSecondsPerStop) / SecondsPerSpectralCatch;

    /// <summary>Does a catch of <paramref name="f"/> advance this mission?</summary>
    public static bool Advances(IFishData data, Mission m, FishInfo f) => !m.Done && m.Kind switch
    {
        MissionKind.Tug => f.Tug == m.Tug,
        MissionKind.MinStars => f.Stars >= m.MinStars,
        MissionKind.Category => data.BonusCategories(f.ItemId).Any(m.Categories.Contains),
        _ => false,
    };

    /// <summary>Extra points-equivalent value of landing <paramref name="yield"/> of <paramref name="f"/> (on top of its points).</summary>
    public static double CatchBonus(IFishData data, EvalContext c, FishInfo f, int yield)
    {
        var e = ExpectedScore(c.Progress);
        var missions = MissionBonus(data, c, f, yield, e);
        double sum = 0;

        if (c.Progress is { } p)
        {
            var cats = data.BonusCategories(f.ItemId);
            foreach (var (cat, target, mult) in Individual)
            {
                if (!cats.Contains(cat)) continue;
                var need = target - (p.IndividualCounts.TryGetValue(cat, out var n) ? n : 0);
                if (need <= 0) continue;
                var straight = need > CatchCapacity(c) * 0.5 ? 0 : (double)Math.Min(yield, need) / need;
                var catches = CatchCapacity(c) * CategoryShare;
                sum += (mult - 1) * e * Share(c, straight,
                    () => ReachChance(need - yield, catches - 1) - ReachChance(need, catches - 1));
            }
            if (c.Spectral)
                foreach (var (target, mult) in SpectralCatchBonuses)
                {
                    var need = target - p.SpectralCatches;
                    if (need <= 0) continue;
                    var straight = need > SpectralCapacity(c) * 0.7 ? 0 : (double)Math.Min(yield, need) / need;
                    var now = c.SecondsLeft / SecondsPerSpectralCatch - 1;
                    var later = p.StopsAfterThis;
                    sum += (mult - 1) * e * Share(c, straight,
                        () => SpectralReachChance(need - yield, now, later) - SpectralReachChance(need, now, later));
                }
        }

        var basePts = (double)f.Points * yield;
        // Missions aren't capped: their fish are often worth few points, and the bonus is what they are caught for.
        var capped = Math.Min(sum, 1.5 * basePts + 20 * yield) + missions;

        // One-off bonuses: "A Rare Catch" / "Catch of a Lifetime" (unknown progress = not caught yet). Only counted
        // for intuition fish (the deliberate chases): a routine bait choice must not count a once-only bonus per cast.
        double oneOff = 0;
        if (!f.NeedsIntuition) return capped;
        if (f.Stars == 4 && c.Progress is not { Caught4Star: true }) oneOff = (RareCatchMult - 1) * e;
        else if (f.Stars == 5 && c.Progress is not { Caught5Star: true }) oneOff = (LifetimeMult - 1) * e;
        return capped + Math.Min(oneOff, 4 * f.Points + 20);
    }

    /// <summary>
    /// What share of a count bonus a catch is worth: how much it raises the chance of reaching it, so about nothing
    /// once the bonus is all but sure or out of reach. It was the even share 1/need, which paid 370 for three fish
    /// towards the 35 spectral catches on a voyage that ended with 49 (08:00 of 2026-12-21, three Triple Hooks).
    /// Leveling keeps the even share, and so does <see cref="EvalContext.GpGuard"/>: a missing-fish chase is played
    /// exactly as before.
    /// </summary>
    private static double Share(EvalContext c, double straight, Func<double> gain)
    {
        return c.Goal == Goal.Leveling || c.GpGuard ? straight : Math.Max(0, gain());
    }

    /// <summary>Chance of at least <paramref name="need"/> more catches when <paramref name="expected"/> are (1 when none are needed).</summary>
    public static double ReachChance(int need, double expected) => need <= 0 ? 1 : MissionPlanner.Chance(expected, need);

    /// <summary>
    /// <see cref="ReachChance"/> for the spectral catches: the big unknown is how many of the later stops get a current
    /// at all, so it is weighed over that number (each at <see cref="MissionPlanner.SpectralChance"/>).
    /// </summary>
    /// <param name="now">Catches expected from the rest of the current running now.</param>
    public static double SpectralReachChance(int need, double now, int laterStops)
    {
        double sum = 0, ways = 1;
        for (var k = 0; k <= laterStops; k++)
        {
            var p = ways * Math.Pow(MissionPlanner.SpectralChance, k) * Math.Pow(1 - MissionPlanner.SpectralChance, laterStops - k);
            sum += p * ReachChance(need, Math.Max(0, now) + k * SpectralCatchesPerCurrent);
            ways *= (double)(laterStops - k) / (k + 1);
        }
        return sum;
    }

    /// <summary>
    /// The missions' share of the catch: each open mission it advances is worth its step of the mission multiplier x
    /// the expected score / fish still needed, times the chance the mission can still be finished
    /// (<see cref="EvalContext.MissionChances"/>, from <see cref="MissionPlanner"/>). Without that look-ahead, a mission
    /// needing more than 80% of all the catches left counts as lost and any other as sure.
    /// <para>
    /// With the look-ahead's count of the fish still to be had (<see cref="EvalContext.MissionCatchable"/>), it is at
    /// least what landing these <paramref name="yield"/> fish now adds to the chance of finishing: late in a voyage,
    /// when the fish left are about what is needed, a Double or Triple Hook can turn a mission from a long shot into a
    /// sure thing, which the even share undercounts (10:00 voyage of 2026-12-16: 5 weak bites short with 2 minutes
    /// left, full GP, and two single hooks).
    /// </para>
    /// </summary>
    public static double MissionBonus(IFishData data, EvalContext c, FishInfo f, int yield, double expectedScore)
    {
        var done = Math.Min(3, c.Missions.Count(m => m.Done));
        var step = MissionMult[Math.Min(3, done + 1)] - MissionMult[done];
        double sum = 0;
        foreach (var m in c.Missions)
        {
            if (!Advances(data, m, f)) continue;
            var need = m.Target - m.Progress;
            if (need <= 0) continue;
            var chance = c.MissionChances is { } chances
                ? chances.GetValueOrDefault(m.Id)
                : need > CatchCapacity(c) * 0.8 ? 0 : 1;
            var share = chance / need * Math.Min(yield, need);
            if (c.MissionCatchable?.TryGetValue(m.Id, out var catchable) == true)
                share = Math.Max(share, ChanceGain(catchable, need, Math.Min(yield, need)));
            if (share <= 0) continue;
            sum += share * step * expectedScore;
        }
        return sum;
    }

    /// <summary>
    /// How much landing <paramref name="landed"/> mission fish now raises the chance of finishing, when
    /// <paramref name="catchable"/> are expected from the rest of the voyage (this cast among them) and
    /// <paramref name="need"/> are still needed.
    /// </summary>
    public static double ChanceGain(double catchable, int need, int landed)
    {
        var rest = Math.Max(0, catchable - 1);
        double Finished(int n) => n <= 0 ? 1 : MissionPlanner.Chance(rest, n);
        return Math.Max(0, Finished(need - landed) - Finished(need));
    }

    private static double Ramp(double expected, double target) => Math.Clamp((expected / target - 0.5) / 0.5, 0, 1);

    /// <summary>
    /// Expected total multiplier of a route from its expected catches: additive (m - 1) x chance, where the count
    /// bonuses ramp from 0 at half the target to 1 at the target, and "any 4-star" is 1 - exp(-expected catches).
    /// Missions are ignored (they are the same on every route).
    /// </summary>
    public static double RouteMultiplier(RouteBonusStats r, bool chaseBlue)
    {
        var bonus = 0.0;
        foreach (var (cat, target, mult) in Individual)
            if (r.CategoryCatches.TryGetValue(cat, out var n)) bonus += (mult - 1) * Ramp(n, target);
        // The two spectral bonuses are separate bonuses: each adds its own (m - 1).
        foreach (var (target, mult) in SpectralCatchBonuses) bonus += (mult - 1) * Ramp(r.SpectralCatches, target);
        bonus += (RareCatchMult - 1) * (1 - Math.Exp(-r.FourStarCatches));
        if (chaseBlue && r.BlueReachable) bonus += (LifetimeMult - 1) * 0.5;
        return 1 + bonus;
    }
}
