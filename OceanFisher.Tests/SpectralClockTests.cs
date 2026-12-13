using System;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests;

public class SpectralClockTests
{
    private static readonly DateTime T0 = new(2026, 12, 13, 10, 0, 0);

    /// <summary>Plays a voyage: each stop is 420 s, with a current (start, end in seconds into the stop) or none.</summary>
    private static (SpectralClock Clock, DateTime Now) Voyage(bool watchedFromAshore, params (int Start, int End)?[] stops)
    {
        var c = new SpectralClock();
        if (watchedFromAshore) c.Ashore();
        var now = T0;
        for (var z = 0; z < stops.Length; z++)
        {
            for (var t = 0; t < 420; t++)
            {
                var on = stops[z] is { } cur && t >= cur.Start && t < cur.End;
                c.Update(now, z, on, 420 - t);
                now = now.AddSeconds(1);
            }
        }
        return (c, now);
    }

    private static float LeftAtStartOfCurrent(SpectralClock c, DateTime now, int zone, float zoneLeft)
    {
        c.Update(now, zone, false, zoneLeft + 1);
        c.Update(now.AddSeconds(1), zone, true, zoneLeft);
        return c.SecondsLeft(now.AddSeconds(1), true, zoneLeft);
    }

    [Fact]
    public void A_first_stop_current_lasts_two_minutes()
    {
        var (c, now) = Voyage(true);
        Assert.Equal(120, LeftAtStartOfCurrent(c, now, 0, 400), 1);
    }

    [Fact]
    public void After_two_stops_without_a_current_it_lasts_three_minutes()
    {
        // The 10:00 Bloodbrine Sea voyage of 2026-12-13: nothing at the first two stops, then a 3-minute current.
        var (c, now) = Voyage(true, null, null);
        Assert.Equal(180, LeftAtStartOfCurrent(c, now, 2, 215), 1);
    }

    [Fact]
    public void After_a_stop_whose_current_ran_its_course_it_lasts_two_minutes()
    {
        var (c, now) = Voyage(true, (100, 220));
        Assert.Equal(120, LeftAtStartOfCurrent(c, now, 1, 400), 1);
    }

    [Fact]
    public void A_current_cut_short_by_the_stop_carries_its_time_over()
    {
        // Began with 120 s left in the stop: ended at 30 s left after 90 s, so 30 s carry to the next one.
        var (c, now) = Voyage(true, (300, 390));
        Assert.Equal(150, LeftAtStartOfCurrent(c, now, 1, 400), 1);
    }

    [Fact]
    public void A_current_never_runs_into_the_last_30_seconds_of_the_stop()
    {
        var (c, now) = Voyage(true);
        Assert.Equal(70, LeftAtStartOfCurrent(c, now, 0, 100), 1);
    }

    [Fact]
    public void A_stop_not_watched_from_its_start_gives_no_extension()
    {
        // Plugin loaded during the first stop: it can't know a current didn't come before it looked.
        var (c, now) = Voyage(false, new (int, int)?[] { null });
        Assert.Equal(120, LeftAtStartOfCurrent(c, now, 1, 400), 1);
    }

    [Fact]
    public void A_current_already_on_when_first_seen_is_given_at_most_a_minute()
    {
        var c = new SpectralClock();
        c.Ashore();
        c.Update(T0, 0, true, 300);
        Assert.Equal(60, c.SecondsLeft(T0, true, 300), 1);
    }

    [Fact]
    public void A_current_still_on_past_its_estimate_is_about_to_end_never_over()
    {
        var (c, now) = Voyage(true);
        LeftAtStartOfCurrent(c, now, 0, 400);
        var later = now.AddSeconds(200);
        c.Update(later, 0, true, 200);
        Assert.Equal(10, c.SecondsLeft(later, true, 200), 1);
        Assert.True(c.SecondsLeft(later, true, 30) > 0);
        Assert.Equal(0, c.SecondsLeft(later, false, 200));
    }

    [Fact]
    public void Time_carried_over_counts_even_when_the_stop_was_not_watched_from_its_start()
    {
        // Plugin loaded during the first stop, before its current: seen begin with 120 s left, cut short at 30 s left.
        var c = new SpectralClock();
        var now = T0;
        for (var t = 200; t < 420; t++)
        {
            c.Update(now, 0, t >= 300 && t < 390, 420 - t);
            now = now.AddSeconds(1);
        }
        Assert.Equal(150, LeftAtStartOfCurrent(c, now, 1, 400), 1);
    }
}
