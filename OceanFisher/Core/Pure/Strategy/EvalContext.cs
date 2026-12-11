using System;
using System.Collections.Generic;

namespace OceanFisher.Core.Pure;

/// <summary>
/// Everything the expected-value model needs about "a place and a moment": built from a snapshot by the engine, or
/// synthesised per stop by <see cref="RouteScorer"/>.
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
    bool UseBonuses = true)
{
    public EvalContext WithIntuition() => IntuitionActive ? this : this with { IntuitionActive = true };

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
        s.Spectral && s.SecondsLeftInSpectral > 0 ? s.SecondsLeftInSpectral : s.SecondsLeftInZone);
}
