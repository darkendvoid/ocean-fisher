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
/// catch is worth towards them: (multiplier - 1) x expected voyage score / catches still needed, capped so the
/// bonus never dwarfs the fish's own points.
/// </summary>
internal static class BonusPlanner
{
    /// <summary>Assumed voyage score when no progress is known.</summary>
    public const double DefaultVoyageScore = 12000;
    public const double SecondsPerCatch = 16;
    public const double SecondsPerSpectralCatch = 8;
    public const double SecondsPerStop = 300;
    public const double SpectralSecondsPerStop = 110;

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
        double sum = 0;

        // Missions need no progress info: the snapshot carries them.
        var done = Math.Min(3, c.Missions.Count(m => m.Done));
        var step = MissionMult[Math.Min(3, done + 1)] - MissionMult[done];
        foreach (var m in c.Missions)
        {
            if (!Advances(data, m, f)) continue;
            var need = m.Target - m.Progress;
            if (need <= 0 || need > CatchCapacity(c) * 0.8) continue;
            sum += step * e / need * Math.Min(yield, need);
        }

        if (c.Progress is { } p)
        {
            var cats = data.BonusCategories(f.ItemId);
            foreach (var (cat, target, mult) in Individual)
            {
                if (!cats.Contains(cat)) continue;
                var need = target - (p.IndividualCounts.TryGetValue(cat, out var n) ? n : 0);
                if (need <= 0 || need > CatchCapacity(c) * 0.5) continue;
                sum += (mult - 1) * e / need * Math.Min(yield, need);
            }
            if (c.Spectral)
                foreach (var (target, mult) in SpectralCatchBonuses)
                {
                    var need = target - p.SpectralCatches;
                    if (need <= 0 || need > SpectralCapacity(c) * 0.7) continue;
                    sum += (mult - 1) * e / need * Math.Min(yield, need);
                }
        }

        var basePts = (double)f.Points * yield;
        var capped = Math.Min(sum, 1.5 * basePts + 20 * yield);

        // One-off bonuses: "A Rare Catch" / "Catch of a Lifetime" (unknown progress = not caught yet). Only counted
        // for intuition fish (the deliberate chases): a routine bait choice must not count a once-only bonus per cast.
        double oneOff = 0;
        if (!f.NeedsIntuition) return capped;
        if (f.Stars == 4 && c.Progress is not { Caught4Star: true }) oneOff = (RareCatchMult - 1) * e;
        else if (f.Stars == 5 && c.Progress is not { Caught5Star: true }) oneOff = (LifetimeMult - 1) * e;
        return capped + Math.Min(oneOff, 4 * f.Points + 20);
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
