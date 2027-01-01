using System;
using System.Numerics;
using Dalamud.Plugin.Services;
using OceanFisher.Core.Pure;
using OceanFisher.Integrations;

namespace OceanFisher.Core.Runs;

public enum WalkResult { Walking, Arrived, Failed }

/// <summary>
/// Walks the character to a point (see <see cref="NavigationIpc"/>): waits for the zone's
/// navmesh, sets off again when the path ends short, notices when the character stops getting anywhere, and gives
/// up after a time limit. Tick-driven; shared by the runs that need to get somewhere.
/// </summary>
public sealed class Walker
{
    /// <summary>The most to wait for a zone's navmesh (a big one can take a minute or two).</summary>
    private static readonly TimeSpan MeshLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan NoPathAfter = TimeSpan.FromSeconds(15);
    private const float ProgressDistance = 0.5f;
    private const int MaxStucks = 3;
    /// <summary>Walks taken but that never turned into a path (no route to the spot).</summary>
    private const int MaxNoPaths = 3;

    private readonly NavigationIpc navigation;
    private readonly IObjectTable objects;
    private DateTime startedAt;
    private DateTime nextAction;
    private DateTime lastProgress;
    private DateTime? meshSince;
    private DateTime progressCheckAt;
    private Vector3 progressFrom;
    private int stucks;
    private int noPaths;
    private bool issued;
    private bool sawPath;
    private Vector3 issuedFrom;

    public Walker(NavigationIpc navigation, IObjectTable objects)
    {
        this.navigation = navigation;
        this.objects = objects;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Begin(DateTime now)
    {
        startedAt = lastProgress = now;
        progressCheckAt = now + StuckAfter;
        nextAction = DateTime.MinValue;
        meshSince = null;
        stucks = 0;
        noPaths = 0;
        issued = sawPath = false;
        Message = null;
        progressFrom = objects.LocalPlayer?.Position ?? Vector3.Zero;
    }

    public void Stop() => navigation.StopMoving();

    /// <summary>One step of the walk to <paramref name="to"/>, arriving when within <paramref name="range"/>.</summary>
    public WalkResult Tick(DateTime now, Vector3 to, float range, TimeSpan timeout, string label)
    {
        var me = objects.LocalPlayer;
        if (me == null) return WalkResult.Walking;
        var distance = Vector3.Distance(me.Position, to);
        if (distance <= range)
        {
            navigation.StopMoving();
            return WalkResult.Arrived;
        }
        Status = $"Walking to {label} ({distance:0} y)";
        if (now - startedAt > timeout)
            return Fail(navigation.Available ? $"Couldn't walk to {label} in time."
                : $"Couldn't walk to {label}: {NavigationRules.NotThere}.");
        if (now < nextAction) return WalkResult.Walking;

        if (navigation.Moving)
        {
            lastProgress = now;
            if (!navigation.PathIsRunning)
            {
                // Still working out the route: that time isn't "stuck".
                progressFrom = me.Position;
                progressCheckAt = now + StuckAfter;
                return WalkResult.Walking;
            }
            sawPath = true;
            noPaths = 0;
            // Moving but going nowhere (a door, a wall, someone in the way).
            if (now >= progressCheckAt)
            {
                if (Vector3.Distance(me.Position, progressFrom) < ProgressDistance)
                {
                    stucks++;
                    navigation.StopMoving();
                    if (stucks >= MaxStucks) return Fail($"The character got stuck on the way to {label}.");
                    Status = $"Stuck on the way to {label}, trying again";
                    nextAction = now + TimeSpan.FromSeconds(1);
                    progressFrom = me.Position;
                    progressCheckAt = now + StuckAfter;
                    return WalkResult.Walking;
                }
                progressFrom = me.Position;
                progressCheckAt = now + StuckAfter;
            }
            return WalkResult.Walking;
        }

        if (navigation.MeshProgress is { } progress)
        {
            meshSince ??= now;
            if (now - meshSince > MeshLimit) return Fail(navigation.MeshFailText("this zone"));
            Status = navigation.MeshWaitText("this zone", progress);
            lastProgress = now;
            nextAction = now + TimeSpan.FromMilliseconds(400);
            return WalkResult.Walking;
        }
        meshSince = null;
        // The last walk we started never became a path and got us nowhere: no route was found.
        if (issued && !sawPath && Vector3.Distance(me.Position, issuedFrom) < ProgressDistance && ++noPaths >= MaxNoPaths)
            return Fail($"MappingTheRealm couldn't find a path to {label}.");
        if (navigation.MoveCloseTo(to, Math.Max(0.5f, range - 0.5f)))
        {
            issued = true;
            sawPath = false;
            issuedFrom = me.Position;
            lastProgress = now;
            progressFrom = me.Position;
            progressCheckAt = now + StuckAfter;
        }
        else if (now - lastProgress > NoPathAfter)
        {
            return Fail($"MappingTheRealm couldn't find a path to {label}.");
        }
        nextAction = now + TimeSpan.FromMilliseconds(1500);
        return WalkResult.Walking;
    }

    private WalkResult Fail(string message)
    {
        Message = message;
        navigation.StopMoving();
        return WalkResult.Failed;
    }
}
