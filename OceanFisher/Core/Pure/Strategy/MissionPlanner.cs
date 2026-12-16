using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>
/// Looks ahead over the rest of the voyage for each open mission: how many of its fish could still be caught, at this
/// stop and the later ones, if the best bait in the bag for them were used, and from that how likely the mission is
/// to be finished. <see cref="BonusPlanner.CatchBonus"/> weighs a mission catch by that chance: a mission whose fish
/// the voyage can't supply is worth next to nothing (casts aren't spent on it), one with plenty to spare is worth its
/// full share of the bonus. The bait choice then weighs the mission's fish against the points it would give up.
/// </summary>
internal sealed class MissionPlanner
{
    /// <summary>A later stop's normal fishing and its spectral current (counted at <see cref="SpectralChance"/>).</summary>
    public const double LaterNormalSeconds = 330, LaterSpectralSeconds = 120;

    /// <summary>Chance a stop gets a spectral current: any player's spectral catch may start one, but none is sure.</summary>
    public const double SpectralChance = 0.5;

    private readonly Availability av;
    private readonly BaitEvaluator ev;
    private readonly IFishData data;

    public MissionPlanner(IFishData data, Availability av, BaitEvaluator ev)
    {
        this.data = data;
        this.av = av;
        this.ev = ev;
    }

    /// <summary>
    /// Chance of catching at least <paramref name="need"/> fish when <paramref name="catchable"/> are expected (catches
    /// come one at a time at random: a Poisson count). About a half when the two are equal.
    /// </summary>
    public static double Chance(double catchable, int need)
    {
        if (need <= 0) return 0;
        if (catchable <= 0) return 0;
        // 1 - P(X < need), summing the terms e^-λ λ^k / k! one after the other.
        double term = Math.Exp(-catchable), below = 0;
        for (var k = 0; k < need; k++)
        {
            below += term;
            term *= catchable / (k + 1);
        }
        return Math.Clamp(1 - below, 0, 1);
    }

    /// <summary>One stretch of fishing still to come: a spot at a time of day for so many seconds.</summary>
    public sealed record Window(uint SpotId, TimeOfDay Time, bool Spectral, uint? WeatherId, double Seconds);

    /// <summary>The fishing left in the voyage: the rest of this stop, then each later stop.</summary>
    public static IReadOnlyList<Window> Windows(FishingSnapshot s)
    {
        var list = new List<Window>();
        var stop = s.Stop;
        var zoneLeft = Math.Max(0, s.SecondsLeftInZone);
        if (s.Spectral)
        {
            var spectral = Math.Min(zoneLeft, Math.Max(0, s.SecondsLeftInSpectral));
            list.Add(new Window(stop.SpectralSpotId, stop.Time, true, null, spectral));
            list.Add(new Window(stop.MainSpotId, stop.Time, false, s.WeatherId, zoneLeft - spectral));
        }
        else
        {
            // A current may still come here: it would take its time from the normal fishing.
            var spectral = s.SpectralDoneThisStop ? 0 : SpectralChance * Math.Min(s.NextSpectralSeconds, Math.Max(0, zoneLeft - 30));
            list.Add(new Window(stop.MainSpotId, stop.Time, false, s.WeatherId, zoneLeft - spectral));
            if (spectral > 0) list.Add(new Window(stop.SpectralSpotId, stop.Time, true, null, spectral));
        }
        foreach (var later in s.LaterStops)
        {
            list.Add(new Window(later.MainSpotId, later.Time, false, null, LaterNormalSeconds - SpectralChance * LaterSpectralSeconds));
            list.Add(new Window(later.SpectralSpotId, later.Time, true, null, SpectralChance * LaterSpectralSeconds));
        }
        return list;
    }

    /// <summary>One open mission seen ahead: fish still needed, fish the rest of the voyage could supply, the chance.</summary>
    public sealed record MissionOutlook(Mission Mission, int Need, double Catchable, double Chance);

    /// <summary>The open missions (not done, understood) and what the rest of the voyage can do for them.</summary>
    public IReadOnlyList<MissionOutlook> Look(FishingSnapshot s)
    {
        var open = s.Missions.Where(m => !m.Done && m.Kind != MissionKind.Unknown).ToList();
        if (open.Count == 0) return Array.Empty<MissionOutlook>();
        var windows = Windows(s);
        bool Has(uint bait) => s.Inventory.TryGetValue(bait, out var n) && n > 0;
        return open.Select(m =>
        {
            var catchable = windows.Sum(w => w.Seconds <= 0 ? 0 : w.Seconds * Rate(s, w, m, Has));
            var need = m.Target - m.Progress;
            return new MissionOutlook(m, need, catchable, Chance(catchable, need));
        }).ToArray();
    }

    /// <summary>Mission id → chance it can still be finished (<see cref="Chance"/>), for the missions not done yet.</summary>
    public IReadOnlyDictionary<uint, double> Outlook(FishingSnapshot s) =>
        Look(s).ToDictionary(o => o.Mission.Id, o => o.Chance);

    /// <summary>Fish advancing <paramref name="m"/> per second with the bait in the bag that gets most of them in this window.</summary>
    public double Rate(FishingSnapshot s, Window w, Mission m, Func<uint, bool> has)
    {
        var ctx = new EvalContext(w.SpotId, w.Time, w.WeatherId, w.Spectral, false, s.Goal, false, false,
            Array.Empty<Mission>(), s.IsInFishLog, UseBonuses: false);
        double best = 0;
        foreach (var bait in av.AtSpot(w.SpotId).SelectMany(f => f.Baits).Select(b => b.BaitId).Distinct().Where(has))
        {
            var d = ev.Distribute(ctx, bait);
            if (d.Fish.Count == 0) continue;
            double hits = 0, seconds = 0, p = 0;
            foreach (var fp in d.Fish)
            {
                if (BonusPlanner.Advances(data, m, fp.Fish)) hits += fp.P;
                seconds += fp.P * ev.CycleSeconds(fp.Fish, bait, 1);
                p += fp.P;
            }
            if (hits <= 0 || p <= 0) continue;
            seconds += d.Escape * seconds / p;
            best = Math.Max(best, hits / seconds);
        }
        return best;
    }
}
