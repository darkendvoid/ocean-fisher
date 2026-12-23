using System;
using System.Collections.Generic;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests;

/// <summary>
/// Boardings passed with nothing in the log to say why (10:00, 12:00 and 14:00 of 2026-12-22, 12:00 and 14:00 of
/// 2026-12-20): the journal says it, once per boarding.
/// </summary>
public class AutoJoinJournalTests
{
    private const long Lead = 300;
    private static readonly long Start = VoyageSchedule.BoardingStart(1000);

    /// <summary>Checks every second from <paramref name="from"/> to <paramref name="to"/> (seconds from the boarding's opening).</summary>
    private static List<MissedBoarding> Run(AutoJoinJournal j, long from, long to, Func<long, AutoJoinSight, AutoJoinSight> with,
        bool on = true)
    {
        var missed = new List<MissedBoarding>();
        for (var t = from; t <= to; t++)
            if (j.See(with(t, new AutoJoinSight(Start + t, on, Lead))) is { } m)
                missed.Add(m);
        return missed;
    }

    private static MissedBoarding One(Func<long, AutoJoinSight, AutoJoinSight> with, bool on = true) =>
        Assert.Single(Run(new AutoJoinJournal(), -600, 2000, with, on));

    [Fact]
    public void A_blocked_boarding_is_a_warning_given_once()
    {
        var m = One((_, s) => s with { Blocker = "in a duty" });
        Assert.Equal(new MissedBoarding(Start, "in a duty", true), m);
    }

    [Fact]
    public void Boardings_two_hours_apart_each_get_their_line()
    {
        var missed = Run(new AutoJoinJournal(), -600, 2 * VoyageSchedule.SlotSeconds + 1100, (_, s) => s with { Blocker = "in combat" });
        Assert.Equal(new[] { Start, Start + VoyageSchedule.SlotSeconds, Start + 2 * VoyageSchedule.SlotSeconds },
            missed.ConvertAll(m => m.Boarding));
    }

    [Fact]
    public void Off_or_under_way_is_not_a_warning()
    {
        Assert.Equal(("Auto-join was off", false), Said(One((_, s) => s, on: false)));
        // Turned off while blocked: the user's choice.
        Assert.False(One((t, s) => s with { On = t < 100, Blocker = "in combat" }).Warn);
        Assert.Equal(("another voyage was under way", false),
            Said(One((_, s) => s with { Busy = true, RunningBoarding = Start - VoyageSchedule.SlotSeconds, Blocker = "in a duty" })));
        Assert.False(One((_, s) => s with { Usable = false }).Warn);
    }

    [Fact]
    public void A_joined_boarding_is_not_reported_however_it_was_joined()
    {
        // By auto-join: under way, then aboard.
        Assert.Empty(Run(new AutoJoinJournal(), -600, 2000,
            (t, s) => s with { Busy = t >= -300, RunningBoarding = t >= -300 ? Start : 0, Aboard = t >= 40 }));
        // By hand, registered in the window's last minute, auto-join off: in the queue, then aboard after it closed.
        Assert.Empty(Run(new AutoJoinJournal(), -600, 2000,
            (t, s) => s with { Blocker = t >= 880 ? "in a duty queue" : null, Aboard = t >= 960 }, on: false));
    }

    [Fact]
    public void A_voyage_still_being_waited_for_is_not_called_missed()
    {
        Assert.Empty(Run(new AutoJoinJournal(), -300, 1500,
            (t, s) => s with { Busy = true, RunningBoarding = Start, Aboard = t >= 1200 }));
    }

    [Fact]
    public void The_users_stop_a_refused_start_and_runs_that_failed_say_so()
    {
        Assert.Equal(("you stopped the voyage", false), Said(One((t, s) =>
            s with { Busy = t is >= -300 and < 10, RunningBoarding = t is >= -300 and < 10 ? Start : 0, StoppedByUser = t >= 10 })));
        Assert.Equal(("it couldn't be started: Lifestream is required (travel) and isn't loaded.", true), Said(One((t, s) =>
            t < -300 ? s : s with { FailedBoarding = Start, FailedWhy = "Lifestream is required (travel) and isn't loaded." })));
        Assert.Equal(("the run to join it ended before boarding", true), Said(One((t, s) =>
            s with { Busy = t is >= -300 and < 10, RunningBoarding = t is >= -300 and < 10 ? Start : 0 })));
        Assert.Equal(("every try ended before boarding", true), Said(One((t, s) =>
            s with { GaveUpBoarding = t >= 100 ? Start : 0 })));
    }

    [Fact]
    public void Nothing_is_claimed_about_a_boarding_that_was_not_watched()
    {
        // Loaded after it closed: not reported. Loaded in its last two minutes: said as that.
        Assert.Empty(Run(new AutoJoinJournal(), 901, 2000, (_, s) => s));
        Assert.Equal(("Ocean Fisher started too late to join it", false),
            Said(Assert.Single(Run(new AutoJoinJournal(), 850, 2000, (_, s) => s))));
        // The computer slept from before boarding until the next one.
        var j = new AutoJoinJournal();
        Assert.Empty(Run(j, -300, -200, (_, s) => s));
        var woke = Run(j, VoyageSchedule.SlotSeconds, VoyageSchedule.SlotSeconds, (_, s) => s);
        Assert.Equal(("Ocean Fisher wasn't updating while it could still be joined", false), Said(Assert.Single(woke)));
    }

    [Fact]
    public void A_state_is_logged_when_it_changes()
    {
        var j = new AutoJoinJournal();
        Assert.Equal("off", j.Changed("off"));
        Assert.Null(j.Changed("off"));
        Assert.Equal("on, waiting", j.Changed("on, waiting"));
        Assert.Equal("off", j.Changed("off"));
    }

    private static (string, bool) Said(MissedBoarding m) => (m.Reason, m.Warn);
}
