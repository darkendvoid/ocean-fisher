using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using OceanFisher.Core.Game;

namespace OceanFisher.Core.Runs;

/// <summary>
/// Waits in the duty queue for the voyage to pop and commences it (the ContentsFinderConfirm window's callback 8).
/// Done once the character is aboard (in the duty) or loading into it. Fails when the queue is lost or the wait
/// runs past a limit.
/// </summary>
public sealed class AcceptDutyRun : IStepRun
{
    private const int CommenceCallback = 8;
    private static readonly TimeSpan FireGap = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan QueueLostAfter = TimeSpan.FromSeconds(20);

    private readonly GameUi ui;
    private readonly ICondition condition;
    private readonly Func<bool> aboard;
    private readonly TimeSpan timeout;
    private readonly IDataManager data;
    private DateTime startedAt;
    private DateTime lastFire = DateTime.MinValue;
    private DateTime? notQueuedSince;
    private bool failed;
    private bool done;

    /// <param name="aboard">True once on the ship (e.g. the ocean director exists); the duty condition counts too.</param>
    /// <param name="timeout">The most to wait for the pop (boarding closes at :15; the pop comes at the latest then).</param>
    public AcceptDutyRun(GameUi ui, ICondition condition, Func<bool>? aboard = null, TimeSpan? timeout = null, IDataManager? data = null)
    {
        this.ui = ui;
        this.condition = condition;
        this.aboard = aboard ?? (() => false);
        this.timeout = timeout ?? TimeSpan.FromMinutes(25);
        this.data = data ?? Plugin.DataManager;
    }

    public string Status { get; private set; } = "Waiting for the voyage to start";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        startedAt = now;
        failed = done = false;
        notQueuedSince = null;
        Message = null;
    }

    public unsafe StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return StepOutcome.Done;

        if (aboard() || condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] || condition[ConditionFlag.BoundByDuty95])
        {
            done = true;
            Message = "Boarded.";
            return StepOutcome.Done;
        }
        var confirm = ui.Ready("ContentsFinderConfirm");
        if (confirm != null && !OceanDuty.PoppedIsOcean(data))
        {
            // Some other duty popped (a queue of the player's own): never commence it.
            Status = "A different duty popped; leaving it alone";
            return StepOutcome.Running;
        }
        if (confirm != null)
        {
            Status = "Boarding";
            notQueuedSince = null;
            if (now - lastFire >= FireGap)
            {
                GameUi.Fire(confirm, CommenceCallback);
                lastFire = now;
            }
            return StepOutcome.Running;
        }
        // BetweenAreas right after commencing is the zone loading in.
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
        {
            notQueuedSince = null;
            return StepOutcome.Running;
        }
        if (condition[ConditionFlag.InDutyQueue] && OceanDuty.QueuedIsOcean(data))
        {
            notQueuedSince = null;
            Status = "Registered, waiting for the voyage to start";
        }
        else
        {
            notQueuedSince ??= now;
            if (now - notQueuedSince > QueueLostAfter)
            {
                Message = "The duty queue was lost (registration cancelled or boarding closed), or the queue isn't the ocean voyage.";
                failed = true;
                return StepOutcome.Failed;
            }
        }
        if (now - startedAt > timeout)
        {
            Message = "The voyage never started.";
            failed = true;
            return StepOutcome.Failed;
        }
        return StepOutcome.Running;
    }

    public void Pause() { }

    public void Resume(DateTime now) { }

    public void Stop() { }
}
