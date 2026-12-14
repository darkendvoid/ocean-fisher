using System;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>
/// Starting a stop's spectral current. Each normal zone has one "Spectral" fish (Spectral Coelacanth, Spectral
/// Grouper...): any catch of it by anyone aboard may start the current. One current per stop at most, and none starts
/// with under 1:30 of the stop left (wiki). Our logs of 2026-12-12/13: 2 of our 15 catches of it before the stop's
/// current started one, 1 s after landing. Nearly all points come in currents (40-60 points/s against 1-4 in normal
/// water; a stop without one scored 384-794), so before the current that fish is worth far more than its points.
/// </summary>
internal static class SpectralTrigger
{
    /// <summary>Chance that one catch of the trigger fish starts the current (2 of 15 in our logs).</summary>
    public const double Chance = 0.13;

    /// <summary>
    /// Share of a current we start that is a gain: others aboard catch the fish too, so it may have come anyway (a
    /// current we start earlier still runs longer before the stop ends).
    /// </summary>
    public const double OwnShare = 0.5;

    /// <summary>No current starts with less than this left in the stop.</summary>
    public const float LatestStartSecondsLeft = 90;

    /// <summary>About how long a cast takes to land its fish: a catch must land before the last 1:30.</summary>
    public const float LandSeconds = 12;

    /// <summary>
    /// The zone's trigger fish: the normal zone's "Spectral" fish, or Spectresaur in Outer Rothlyt Sound, the one zone
    /// whose trigger isn't named "Spectral" (the 04:00 voyage of 2026-12-14 never fished for it). Nothing in the data
    /// marks it otherwise: the other 100-point, 4-star fish without intuition include Junior Jinbei.
    /// </summary>
    public static bool IsTrigger(FishInfo f) =>
        !f.Spectral && (f.Name.StartsWith("Spectral ", StringComparison.Ordinal) || f.Name == "Spectresaur");

    /// <summary>
    /// This stop can still get a current from a catch made now: enabled, normal water, none yet this stop, and the
    /// catch lands before the last 1:30. (Whether the trigger fish can bite now is <see cref="Available"/>.)
    /// </summary>
    public static bool WindowOpen(FishingSnapshot s, StrategySettings st) =>
        st.FishForSpectralCurrent && !s.Spectral && !s.SpectralDoneThisStop &&
        s.SecondsLeftInZone > LatestStartSecondsLeft + LandSeconds;

    /// <summary>The trigger fish can bite here now (time of day and weather allowing).</summary>
    public static bool Available(Availability av, EvalContext c) => av.Available(c).Any(IsTrigger);

    /// <summary>Length of a current started by a catch landing now: 2 or 3 minutes, cut 30 s before the stop ends.</summary>
    public static float Duration(FishingSnapshot s) =>
        Math.Max(0, Math.Min(s.NextSpectralSeconds, s.SecondsLeftInZone - LandSeconds - SpectralClock.EndsWithZoneLeft));
}
