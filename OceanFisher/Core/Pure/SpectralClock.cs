using System;

namespace OceanFisher.Core.Pure;

/// <summary>
/// How long a spectral current lasts, by the game's rules: 2 minutes, or 3 when the stop before had none; one cut
/// short by its stop's end carries what it had left over to the next (to at most 3 minutes); and it always ends when
/// the stop has 30 s left. Fed what the game shows (aboard, zone, current on or off, seconds left in the zone).
/// </summary>
public sealed class SpectralClock
{
    public const float BaseSeconds = 120f;
    public const float MaxSeconds = 180f;
    /// <summary>A current ends when the stop has this much time left.</summary>
    public const float EndsWithZoneLeft = 30f;
    /// <summary>What is assumed left of a current that has outlasted its estimate (never "over": that read as no current).</summary>
    public const float OverrunSeconds = 10f;
    /// <summary>A current seen already running: it could be nearly over, so at most this much is assumed left.</summary>
    public const float SeenMidCurrentSeconds = 60f;

    private bool sawAshore;          // watched this voyage from before boarding
    private int zone = -1;
    private bool zoneSeenWhole;      // watched this zone from its start
    private bool zoneHadCurrent;
    private float nextSeconds = BaseSeconds;
    private bool wasOn;
    private bool observedOff;

    /// <summary>When the current one began (null when none).</summary>
    public DateTime? Start { get; private set; }

    /// <summary>True when the current one was seen to begin; false when it was already on when first seen.</summary>
    public bool StartKnown { get; private set; }

    /// <summary>The current one's expected length (when <see cref="StartKnown"/>), before the stop's 30 s cut.</summary>
    public float Duration { get; private set; }

    /// <summary>How long a current that begins in this stop would last (before the stop's 30 s cut).</summary>
    public float NextSeconds => nextSeconds;

    /// <summary>The stop being watched has had a current (on now, or over).</summary>
    public bool ZoneHadCurrent => zoneHadCurrent;

    /// <summary>A line for the log when a current begins or ends (null otherwise); read once per update.</summary>
    public string? Event { get; private set; }

    public void Ashore()
    {
        sawAshore = true;
        zone = -1;
        zoneSeenWhole = false;
        zoneHadCurrent = false;
        nextSeconds = BaseSeconds;
        wasOn = false;
        observedOff = false;
        Start = null;
        StartKnown = false;
        Event = null;
    }

    public void Update(DateTime now, int zoneIndex, bool on, float zoneLeft)
    {
        Event = null;
        if (zoneIndex != zone)
        {
            // The next current's length follows from the stop just left, if it was watched from its start.
            if (zone >= 0 && zoneSeenWhole && !zoneHadCurrent) nextSeconds = MaxSeconds;
            else if (zone >= 0 && !zoneSeenWhole && !zoneHadCurrent) nextSeconds = BaseSeconds;
            else if (zone < 0) nextSeconds = BaseSeconds;
            // (a stop with a current set nextSeconds when that current ended)
            zoneSeenWhole = zone >= 0 || sawAshore;
            zone = zoneIndex;
            zoneHadCurrent = false;
            wasOn = false;
            observedOff = false;
            Start = null;
            StartKnown = false;
        }
        if (on && !wasOn)
        {
            Start = now;
            StartKnown = observedOff;
            Duration = StartKnown ? nextSeconds : BaseSeconds;
            zoneHadCurrent = true;
            nextSeconds = BaseSeconds;
            Event = StartKnown
                ? $"Spectral current began: about {Math.Min(Duration, Math.Max(0, zoneLeft - EndsWithZoneLeft)):0} s"
                : "Spectral current already running when first seen";
        }
        else if (!on && wasOn && Start is { } start)
        {
            var lasted = (float)(now - start).TotalSeconds;
            // Cut short by the stop's end: what it had left goes to the next one.
            if (StartKnown && zoneLeft <= EndsWithZoneLeft + 3 && Duration - lasted > 3)
                nextSeconds = Math.Min(MaxSeconds, BaseSeconds + (Duration - lasted));
            Event = $"Spectral current ended after {lasted:0} s ({(StartKnown ? $"expected {Duration:0} s" : "start not seen")}, {zoneLeft:0} s left in the stop)";
            Start = null;
            StartKnown = false;
        }
        if (!on) observedOff = true;
        wasOn = on;
    }

    /// <summary>Estimated seconds left of the current (0 when none; never 0 while one is on).</summary>
    public float SecondsLeft(DateTime now, bool on, float zoneLeft)
    {
        if (!on || Start is not { } start) return 0;
        var elapsed = (float)(now - start).TotalSeconds;
        var left = StartKnown ? Duration - elapsed : Math.Min(SeenMidCurrentSeconds, BaseSeconds - elapsed);
        var cap = Math.Max(0f, zoneLeft - EndsWithZoneLeft);
        var estimate = Math.Min(left, cap);
        return Math.Max(estimate, Math.Min(OverrunSeconds, Math.Max(1f, cap)));
    }
}
