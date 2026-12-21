using System;

namespace OceanFisher.Core.Pure;

/// <summary>What to do with Automator when the voyage hands it back.</summary>
public enum HandBack
{
    /// <summary>We never paused it (or have handed it back already).</summary>
    Nothing,

    /// <summary>Still paused: resume it.</summary>
    Resume,

    /// <summary>Stopped, by the user or for a reason of its own: leave it.</summary>
    LeaveStopped,

    /// <summary>Reloaded under us, which lost the run we paused: start it again.</summary>
    Start,

    /// <summary>Reloaded or gone, and not to be started from here: the user has to.</summary>
    Tell,
}

/// <summary>
/// Automator while we hold it paused: whether it is still the run we paused, was stopped, or was reloaded (which drops
/// the run; on 2026-12-20 that took 1.4 s during a voyage and was taken for a stop). The evidence comes from its
/// StateChanged event, the once-a-second poll and Dalamud's plugin list, any of which may miss it. Thread safe.
/// </summary>
public sealed class AutomatorHold
{
    /// <summary>The reason Automator stops with when it is unloaded (it only says so when a run was active).</summary>
    public const string UnloadedReason = "Plugin unloaded";

    private readonly object gate = new();
    private bool holding;
    private bool stopped;    // a StateChanged("Idle") other than an unload
    private bool seenIdle;   // polled Idle with no sign of a reload
    private bool reloaded;
    private string runName = "";

    /// <summary>We paused a running Automator and haven't handed it back.</summary>
    public bool Holding
    {
        get { lock (gate) return holding; }
    }

    /// <summary>The sequence it was running when we paused it ("" when it didn't say).</summary>
    public string RunName
    {
        get { lock (gate) return runName; }
    }

    public void Reset()
    {
        lock (gate)
        {
            holding = stopped = seenIdle = reloaded = false;
            runName = "";
        }
    }

    /// <summary>We paused a running Automator (at the hand-off, or again during the voyage).</summary>
    public void Paused(string? name)
    {
        lock (gate)
        {
            holding = true;
            stopped = seenIdle = reloaded = false;
            if (!string.IsNullOrEmpty(name)) runName = name;
        }
    }

    public void Changed(string state, string reason)
    {
        lock (gate)
        {
            if (!holding) return;
            if (state == "Running") stopped = seenIdle = false;
            else if (state != "Idle") return;
            else if (reason == UnloadedReason)
            {
                // Proof that the run was still there when it was unloaded.
                reloaded = true;
                stopped = seenIdle = false;
            }
            else stopped = true;
        }
    }

    /// <summary>Automator.GetState as polled; null when it doesn't answer.</summary>
    public void Polled(string? state)
    {
        lock (gate)
        {
            if (!holding) return;
            if (state == null) reloaded = true;
            else if (state == "Running") stopped = seenIdle = false;
            else if (state == "Idle" && !reloaded) seenIdle = true;
        }
    }

    /// <summary>Dalamud loaded, unloaded or updated Automator.</summary>
    public void Reloaded()
    {
        lock (gate)
            if (holding) reloaded = true;
    }

    /// <summary>Decides the hand-back and lets go of Automator.</summary>
    /// <param name="state">Automator.GetState now; null when it doesn't answer.</param>
    /// <param name="mayStart">False while we're being unloaded ourselves: never start a run then.</param>
    public HandBack Release(string? state, bool mayStart)
    {
        lock (gate)
        {
            if (!holding) return HandBack.Nothing;
            holding = false;
            var wasStopped = stopped || seenIdle;
            return state switch
            {
                null => wasStopped ? HandBack.LeaveStopped : HandBack.Tell,
                // Idle with no sign of a reload: something stopped it.
                "Idle" when wasStopped || !reloaded => HandBack.LeaveStopped,
                "Idle" => mayStart ? HandBack.Start : HandBack.Tell,
                _ => HandBack.Resume,
            };
        }
    }
}
