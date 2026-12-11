using System;
using System.Numerics;
using Dalamud.Plugin.Services;
using OceanFisher.Integrations;

namespace OceanFisher.Core.Runs;

/// <summary>
/// Walks to a point with vnavmesh (<c>SimpleMove.PathfindAndMoveCloseTo</c>) and finishes once within range.
/// Fails after a time limit, when vnavmesh finds no path, or when the character keeps getting stuck.
/// </summary>
public sealed class WalkToRun : IStepRun
{
    private readonly Walker walker;
    private readonly IObjectTable objects;
    private readonly IClientState clientState;
    private readonly uint territory;
    private readonly Vector3 target;
    private readonly float range;
    private readonly TimeSpan timeout;
    private readonly string label;
    private bool done;
    private bool failed;

    /// <param name="territory">The zone the point is in (0 = don't check); in another zone the run fails.</param>
    public WalkToRun(VnavmeshIpc vnavmesh, IObjectTable objects, IClientState clientState, Vector3 target, float range = 3f,
        string label = "the destination", uint territory = 0, TimeSpan? timeout = null)
    {
        walker = new Walker(vnavmesh, objects);
        this.objects = objects;
        this.clientState = clientState;
        this.target = target;
        this.range = range;
        this.label = label;
        this.territory = territory;
        this.timeout = timeout ?? TimeSpan.FromMinutes(5);
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        done = failed = false;
        Message = null;
        Status = $"Walking to {label}";
        if (territory != 0 && clientState.TerritoryType != territory)
        {
            Message = $"Not in the right zone to walk to {label}.";
            failed = true;
            return;
        }
        walker.Begin(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return StepOutcome.Done;
        if (objects.LocalPlayer == null) return StepOutcome.Running;
        switch (walker.Tick(now, target, range, timeout, label))
        {
            case WalkResult.Arrived:
                done = true;
                Message = $"Arrived at {label}.";
                return StepOutcome.Done;
            case WalkResult.Failed:
                failed = true;
                Message = walker.Message;
                return StepOutcome.Failed;
            default:
                Status = walker.Status;
                return StepOutcome.Running;
        }
    }

    public void Pause() => walker.Stop();

    public void Resume(DateTime now) => walker.Begin(now);

    public void Stop() => walker.Stop();
}
