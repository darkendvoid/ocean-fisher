using System;
using System.Text.RegularExpressions;

namespace OceanFisher.Core.Pure;

/// <summary>What the hand-off does about AutoRetainer this tick.</summary>
public enum AutoRetainerStep
{
    /// <summary>Nothing to wait for (or we've already stopped waiting): go on.</summary>
    Clear,

    /// <summary>The wait begins: say so.</summary>
    Started,

    /// <summary>Still waiting.</summary>
    Waiting,

    /// <summary>Waited long enough (said once): stop its tasks and go on.</summary>
    GiveUp,
}

/// <summary>
/// How long the hand-off waits for AutoRetainer: while it is busy, while its multi mode is on (it can take the
/// character again at any moment) or while Automator holds itself paused for it. Never past the point where the
/// voyage would be missed, and only once a voyage: multi mode may be left on for good.
/// </summary>
public sealed class AutoRetainerWait
{
    /// <summary>A Grand Company delivery took about 2 minutes on 2026-12-14.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    /// <summary>While Automator holds itself for AutoRetainer: single-character hand-overs took 20 s to 6 minutes.</summary>
    public static readonly TimeSpan HoldLimit = TimeSpan.FromMinutes(8);

    /// <summary>Stop waiting this long before the hand-off gives the voyage up.</summary>
    public const long DeadlineMarginSeconds = 60;

    private DateTime? since;
    private bool held;

    /// <summary>We stopped waiting on this voyage.</summary>
    public bool GivenUp { get; private set; }

    /// <summary>The limit of the wait under way (or of the one just given up).</summary>
    public TimeSpan CurrentLimit => held ? HoldLimit : Limit;

    public void Reset()
    {
        since = null;
        held = false;
        GivenUp = false;
    }

    /// <param name="secondsUntilLate">Until the hand-off gives the voyage up (<see cref="long.MaxValue"/> without one).</param>
    public AutoRetainerStep Check(DateTime now, bool busy, bool multiMode, bool automatorHolds, long secondsUntilLate)
    {
        if (GivenUp || !(busy || multiMode || automatorHolds))
        {
            since = null;
            if (!GivenUp) held = false;
            return AutoRetainerStep.Clear;
        }
        held |= automatorHolds;
        var started = since == null;
        since ??= now;
        if (now - since.Value >= CurrentLimit || secondsUntilLate <= DeadlineMarginSeconds)
        {
            GivenUp = true;
            return AutoRetainerStep.GiveUp;
        }
        return started ? AutoRetainerStep.Started : AutoRetainerStep.Waiting;
    }
}

/// <summary>Reads Automator's status for its own AutoRetainer hold.</summary>
public static class AutoRetainerHold
{
    private static readonly Regex Waiting = new(@"\b(wait|waiting|handling)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Name = new(@"auto\s*retainer", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Automator is paused and says it waits for (or hands over to) AutoRetainer. Its status is the bare hold reason,
    /// "Waiting for AutoRetainer (retainers ready)"; "Paused: " is only in its activity log, and until 2026-12-20 we
    /// required it, so a voyage set off during a hand-over and was aborted.
    /// </summary>
    public static bool Matches(string? state, string? status) =>
        string.Equals(state, "Paused", StringComparison.OrdinalIgnoreCase)
        && status != null && Name.IsMatch(status) && Waiting.IsMatch(status);
}
