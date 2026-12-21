using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>
/// Everything the expected-value model needs about "a place and a moment": built from a snapshot by the engine, or
/// synthesised per stop by <see cref="RouteScorer"/>. <see cref="TriggerValue"/>: what a catch of the zone's trigger
/// fish adds for the spectral current it may start (0 when none can come; see <see cref="SpectralTrigger"/>).
/// <see cref="MissionChances"/>: mission id → chance the voyage can still finish it (<see cref="MissionPlanner"/>);
/// null when not looked ahead. <see cref="MissionCatchable"/>: mission id → its fish the rest of the voyage could
/// supply (the look-ahead's expected count), for what landing a few more of them now does to that chance.
/// </summary>
internal sealed record EvalContext(
    uint SpotId,
    TimeOfDay Time,
    uint? WeatherId,
    bool Spectral,
    bool IntuitionActive,
    Goal Goal,
    bool CanTripleHook,
    bool CanDoubleHook,
    IReadOnlyList<Mission> Missions,
    Func<uint, bool> IsInLog,
    VoyageProgress? Progress = null,
    float SecondsLeft = 300,
    bool UseBonuses = true,
    IReadOnlyDictionary<uint, int>? IntuitionEarnedBy = null,
    double TriggerValue = 0,
    IReadOnlyDictionary<uint, double>? MissionChances = null,
    IReadOnlyDictionary<uint, double>? MissionCatchable = null,
    float IntuitionSecondsLeft = float.MaxValue,
    bool ChumAhead = false,
    FishInfo? TriggerFor = null,
    IReadOnlyDictionary<uint, int>? TestEarnedBy = null)
{
    /// <summary>Planning as if intuition were up for any fish (the chase being weighed would earn it).</summary>
    public EvalContext WithIntuition() =>
        IntuitionActive && IntuitionEarnedBy == null && IntuitionSecondsLeft == float.MaxValue ? this
            : this with { IntuitionActive = true, IntuitionEarnedBy = null, IntuitionSecondsLeft = float.MaxValue,
                          TestEarnedBy = IntuitionEarnedBy ?? TestEarnedBy };

    /// <summary>
    /// Whether the active intuition is for this fish: its requirement is what earned it. With no record of how it
    /// was earned (null), any intuition fish may be the one.
    /// </summary>
    public bool IntuitionFor(FishInfo f) => IntuitionEarnedFor(f) && BitesInTime(f);

    /// <summary>The active intuition was earned by this fish's requirement (the time left is not looked at).</summary>
    public bool IntuitionEarnedFor(FishInfo f) =>
        IntuitionActive && (IntuitionEarnedBy is not { } earned ||
                            f.Intuition.All(r => earned.GetValueOrDefault(r.ItemId) >= r.Count));

    /// <summary>
    /// The narrow time-of-day exception: the game gave the intuition for this fish (we saw its requirement earn it), and
    /// the fish is missing from the log, so it is chased whatever time of day its data says. The game's own intuition
    /// is the evidence being tested. 18:22 voyage of 2026-12-20: Hells' Claw (listed at sunset only) got its
    /// intuition ("The sea temperature rises") in Open Ruby Sea's spectral current at night. Needs a known record of
    /// what earned it (kept by <see cref="WithIntuition"/> as <see cref="TestEarnedBy"/>), so planning ahead with no
    /// intuition up never counts.
    /// </summary>
    public bool IntuitionTimeTest(FishInfo f) =>
        IntuitionActive && (IntuitionEarnedBy ?? TestEarnedBy) is { } earned && f.NeedsIntuition && !IsInLog(f.ItemId) &&
        !Availability.TimeOk(f, Time) && f.Intuition.All(r => earned.GetValueOrDefault(r.ItemId) >= r.Count);

    /// <summary>
    /// A fresh cast can still bring the fish while its intuition is up: its earliest bite (under Chum when it will be
    /// used) plus a second to cast. Only judged for a cast about to be made (<see cref="ForCast"/>); a line already out
    /// is judged by its own cast time. 04:00 voyage of 2026-12-17: Pill Bug was cast twice for Seafaring Toad (a !!! at
    /// 9 s or later) with 6 and 2 s of its 15 s intuition left.
    /// </summary>
    private bool BitesInTime(FishInfo f)
    {
        if (IntuitionSecondsLeft == float.MaxValue) return true;
        var earliest = f.Baits.Concat(f.Mooches).Select(o => (double)(o.Bite?.Min ?? 0)).DefaultIfEmpty(0).Min();
        if (ChumAhead) earliest = FishingIds.ChumBite(earliest);
        return IntuitionSecondsLeft >= earliest + 1;
    }

    /// <summary>For choosing a fresh cast: an intuition fish counts only while a cast now can still bring it in time.</summary>
    /// <remarks>A Chum still to be used takes its second before the cast (<see cref="FishingIds.ChumUseSeconds"/>).</remarks>
    public EvalContext ForCast(FishingSnapshot s, bool chumAhead) =>
        s.IntuitionActive
            ? this with
            {
                IntuitionSecondsLeft = s.IntuitionSecondsLeft - (chumAhead && !s.ChumActive ? FishingIds.ChumUseSeconds : 0),
                ChumAhead = chumAhead,
            }
            : this;

    public static EvalContext From(FishingSnapshot s, StrategySettings st) => new(
        s.Spectral ? s.Stop.SpectralSpotId : s.Stop.MainSpotId,
        s.Stop.Time,
        s.WeatherId,
        s.Spectral,
        s.IntuitionActive,
        s.Goal,
        GpPlanner.CanTripleHook(s, st),
        GpPlanner.CanDoubleHook(s, st),
        s.Missions,
        s.IsInFishLog,
        s.Progress,
        s.Spectral ? s.SecondsLeftInSpectral : s.SecondsLeftInZone,
        IntuitionEarnedBy: s.IntuitionActive ? s.IntuitionEarnedBy : null);
}
