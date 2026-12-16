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
    IReadOnlyDictionary<uint, double>? MissionCatchable = null)
{
    /// <summary>Planning as if intuition were up for any fish (the chase being weighed would earn it).</summary>
    public EvalContext WithIntuition() =>
        IntuitionActive && IntuitionEarnedBy == null ? this : this with { IntuitionActive = true, IntuitionEarnedBy = null };

    /// <summary>
    /// Whether the active intuition is for this fish: its requirement is what earned it. With no record of how it
    /// was earned (null), any intuition fish may be the one.
    /// </summary>
    public bool IntuitionFor(FishInfo f) =>
        IntuitionActive && (IntuitionEarnedBy is not { } earned ||
                            f.Intuition.All(r => earned.GetValueOrDefault(r.ItemId) >= r.Count));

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
