namespace OceanFisher.Core.Pure;

/// <summary>What auto-join saw on one of its once-a-second checks, for <see cref="AutoJoinJournal"/>.</summary>
/// <param name="Now">Unix seconds.</param>
/// <param name="On">The Auto-join switch.</param>
/// <param name="LeadSeconds">How long before boarding opens it sets off.</param>
public sealed record AutoJoinSight(long Now, bool On, long LeadSeconds)
{
    /// <summary>A voyage run is under way.</summary>
    public bool Busy { get; init; }
    /// <summary>The boarding that run is for (0: none under way, or one started aboard by hand).</summary>
    public long RunningBoarding { get; init; }
    /// <summary>On an ocean fishing ship, however we got there.</summary>
    public bool Aboard { get; init; }
    /// <summary>Why a voyage can't start right now (null when it can).</summary>
    public string? Blocker { get; init; }
    /// <summary>The boarding watched (<see cref="AutoJoinJournal.Watched"/>) has a voyage the line setting and quests allow.</summary>
    public bool Usable { get; init; } = true;
    /// <summary>The boarding auto-join couldn't start a run for, and what it was told.</summary>
    public long FailedBoarding { get; init; }
    public string? FailedWhy { get; init; }
    /// <summary>The boarding auto-join gave up on after its tries.</summary>
    public long GaveUpBoarding { get; init; }
    /// <summary>The last run was ended by the user's Stop.</summary>
    public bool StoppedByUser { get; init; }
}

/// <summary>A boarding that went by without being joined.</summary>
/// <param name="Warn">Auto-join was on and meant to take it: worth the Activity log, not only the debug log.</param>
public sealed record MissedBoarding(long Boarding, string Reason, bool Warn);

/// <summary>
/// What auto-join has to say for the logs: each change of its state, and each boarding that went by without being
/// joined, once. It only showed on the Status tab, so the boardings of 10:00 to 14:00 on 2026-12-22 passed with nothing
/// to tell why. Both lines board at once, so a boarding is one two-hour slot. Pure: it watches, and changes nothing
/// about when voyages start.
/// </summary>
public sealed class AutoJoinJournal
{
    /// <summary>A voyage registered for late boards shortly after the window closes: a miss is only called after this.</summary>
    public const long PopSeconds = 120;
    /// <summary>A run isn't started with less than this of boarding left (the scheduler's MinWindowSeconds).</summary>
    private const long TooLateSeconds = 120;
    /// <summary>A last look older than this, when a boarding is judged, says nothing of why it was missed.</summary>
    private const long StaleSeconds = 60;

    private string? state;
    private Watch? watch;
    private long judged;

    private sealed class Watch
    {
        public long Boarding;
        /// <summary>The last check while it could still have been joined.</summary>
        public AutoJoinSight? Last;
        public bool Aboard, Ran, Stopped, GaveUp;
        public string? Failed;
    }

    /// <summary>The boarding being watched at <paramref name="now"/>: the one auto-join would have set off for, or the last one.</summary>
    public static long Watched(long now, long leadSeconds) =>
        VoyageSchedule.BoardingStart(VoyageSchedule.SlotAt(now + leadSeconds));

    /// <summary>The state when it differs from the last one given, else null. Keep countdowns out of it.</summary>
    public string? Changed(string now)
    {
        if (now == state) return null;
        state = now;
        return now;
    }

    /// <summary>Takes in one check; the boarding just found to have been missed, else null.</summary>
    public MissedBoarding? See(AutoJoinSight s)
    {
        var boarding = Watched(s.Now, s.LeadSeconds);
        MissedBoarding? missed = null;
        if (watch != null)
        {
            var closed = watch.Boarding + VoyageSchedule.BoardingSeconds + PopSeconds;
            var waiting = s.Busy && s.RunningBoarding == watch.Boarding && !s.Aboard;   // still waiting for the voyage
            if (watch.Boarding == boarding) Note(watch, s);
            if (watch.Boarding != boarding || s.Now >= closed && !waiting)
            {
                missed = Judge(watch);
                judged = watch.Boarding;
                watch = null;
            }
        }
        // Only a boarding still open (or to come) can be watched: one over before the first look is not reported.
        if (watch == null && boarding != judged && s.Now < boarding + VoyageSchedule.BoardingSeconds)
        {
            watch = new Watch { Boarding = boarding };
            Note(watch, s);
        }
        return missed;
    }

    private static void Note(Watch w, AutoJoinSight s)
    {
        if (s.Aboard && s.Now >= w.Boarding) w.Aboard = true;
        if (s.Busy && s.RunningBoarding == w.Boarding) w.Ran = true;
        if (w.Ran && !s.Busy && s.StoppedByUser) w.Stopped = true;
        if (s.FailedBoarding == w.Boarding) w.Failed = s.FailedWhy ?? "no reason given";
        if (s.GaveUpBoarding == w.Boarding) w.GaveUp = true;
        if (s.Now <= w.Boarding + VoyageSchedule.BoardingSeconds - TooLateSeconds) w.Last = s;
    }

    private static MissedBoarding? Judge(Watch w)
    {
        if (w.Aboard) return null;
        var last = w.Last;
        var on = last?.On ?? false;
        MissedBoarding Because(string reason, bool warn) => new(w.Boarding, reason, warn);
        if (w.Stopped) return Because("you stopped the voyage", false);
        if (w.Failed != null) return Because("it couldn't be started: " + w.Failed, true);
        if (w.GaveUp) return Because("every try ended before boarding", true);
        if (w.Ran) return Because("the run to join it ended before boarding", on);
        if (last == null) return Because("Ocean Fisher started too late to join it", false);
        if (last.Now < w.Boarding + VoyageSchedule.BoardingSeconds - TooLateSeconds - StaleSeconds)
            return Because("Ocean Fisher wasn't updating while it could still be joined", false);
        if (!last.On) return Because("Auto-join was off", false);
        if (last.Busy) return Because("another voyage was under way", false);
        if (last.Blocker != null) return Because(last.Blocker, true);
        if (!last.Usable) return Because("the line setting and finished quests allow neither of its voyages", false);
        return Because("nothing was seen in the way", true);
    }
}
